using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Credentials;
using Medinilla.Transport.Redis.Gateway;
using Medinilla.Transport.Redis.Tests.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;
using System.Text;
using ChargerCredentialRecord = Medinilla.Core.Abstractions.Security.ChargerCredentialRecord;

namespace Medinilla.Transport.Redis.Tests.Credentials;

// Real Redis only. Every test returns early when MEDINILLA_REDIS_TEST_URI is unset.
public class RedisCredentialRedisShould
{
    private static readonly ChargerCredentialRecord Record =
        ChargerCredentialHasher.Create(Encoding.UTF8.GetBytes("0123456789abcdef"), version: 1);

    private static ConnectionMultiplexer? Connect()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        return string.IsNullOrWhiteSpace(redisUri)
            ? null
            : ConnectionMultiplexer.Connect(redisUri);
    }

    [Fact]
    public async Task NeverReplaceANewerVersionAndSetTheTtl()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = $"cr-{Guid.NewGuid():N}";
        var key = RedisCredentialKeys.Cache(charger);
        var db = mux.GetDatabase();
        var cache = new RedisChargerCredentialCache(mux, new RedisTransportOptions());
        var revoked = new ChargerCredentialRecord(2, true, [], [], 0);

        try
        {
            await cache.WriteAsync(charger, revoked);
            await cache.WriteAsync(charger, Record);

            var stored = await cache.GetAsync(charger);
            Assert.NotNull(stored);
            Assert.Equal(2, stored!.Version);
            Assert.True(stored.Revoked);
            Assert.Empty(stored.Hash);

            var fields = await db.HashGetAsync(key, [RedisCredentialKeys.VersionField, RedisCredentialKeys.RecordField]);
            Assert.Equal("2", fields[0].ToString());
            Assert.False(fields[1].IsNullOrEmpty);

            var ttl = await db.KeyTimeToLiveAsync(key);
            Assert.NotNull(ttl);
            Assert.InRange(ttl!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10));
        }
        finally
        {
            await db.KeyDeleteAsync(key);
        }
    }

    [Fact]
    public async Task KeepARevokedMarkerWhenASlowLookupFinishesLater()
    {
        using var mux = Connect();
        if (mux is null) return;

        var charger = $"cr-{Guid.NewGuid():N}";
        var key = RedisCredentialKeys.Cache(charger);
        try
        {
            var cache = new RedisChargerCredentialCache(mux, new RedisTransportOptions());
            var source = new GatedSource(Record);
            var publisher = new RecordingPublisher();
            var handler = new RedisCredentialRequestHandler(
                source,
                cache,
                publisher,
                NullLogger<RedisCredentialRequestHandler>.Instance);
            var notifier = new RedisChargerCredentialNotifier(
                cache,
                Mock.Of<ICredentialDisconnectBroadcaster>());

            var slow = handler.HandleAsync(new QueuedMessageRequest
            {
                ClientIdentifier = charger,
                RoutingKey = "reply",
                CredentialRequest = new ChargerCredentialRequest { RequestId = "req-1" },
            });
            await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var revoked = new ChargerCredentialRecord(2, true, [], [], 0);
            await notifier.ChangedAsync(charger, revoked, disconnect: false);
            source.Release.TrySetResult();
            await slow.WaitAsync(TimeSpan.FromSeconds(5));

            var stored = await cache.GetAsync(charger);
            Assert.NotNull(stored);
            Assert.Equal(2, stored!.Version);
            Assert.True(stored.Revoked);
        }
        finally
        {
            await mux.GetDatabase().KeyDeleteAsync(key);
        }
    }

    [Fact]
    public async Task CloseAConnectionOnAnotherGatewayOnRevoke()
    {
        using var coreMux = Connect();
        if (coreMux is null) return;
        using var gatewayMux = Connect();
        if (gatewayMux is null) return;

        var charger = $"cr-{Guid.NewGuid():N}";
        var key = RedisCredentialKeys.Cache(charger);
        var cache = new RedisChargerCredentialCache(coreMux, new RedisTransportOptions());
        var notifier = new RedisChargerCredentialNotifier(
            cache,
            new RedisCredentialDisconnectBroadcaster(coreMux.GetSubscriber()));
        var connections = new RecordingConnections();
        var subscriber = new RedisCredentialDisconnectSubscriber(
            gatewayMux.GetSubscriber(),
            connections,
            NullLogger<RedisCredentialDisconnectSubscriber>.Instance);

        await subscriber.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(
                () => Volatile.Read(ref subscriber.Subscribed) == 1,
                "the gateway to subscribe");

            await notifier.ChangedAsync(charger, new ChargerCredentialRecord(2, true, [], [], 0), disconnect: true);

            var closed = await connections.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(charger, closed.ChargerId);
            Assert.Equal("Credential revoked", closed.Reason);
        }
        finally
        {
            await subscriber.StopAsync(CancellationToken.None);
            await coreMux.GetDatabase().KeyDeleteAsync(key);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail($"Timed out waiting for {because}.");
    }

    private sealed class GatedSource(ChargerCredentialRecord record) : IChargerCredentialSource
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ChargerCredentialLookupResult> GetAsync(
            string chargerId,
            bool refresh,
            CancellationToken ct = default)
        {
            Entered.TrySetResult();
            await Release.Task;
            return ChargerCredentialLookupResult.Found(record);
        }
    }

    private sealed class RecordingPublisher : IMessagePublisher
    {
        public Task PublishAsync(string channel, byte[] payload, CancellationToken ct = default) =>
            Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    private sealed class RecordingConnections : IChargerConnections
    {
        public TaskCompletionSource<(string ChargerId, string Reason)> Closed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> SendAsync(
            string chargerId,
            string connectionId,
            byte[] frame,
            CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task CloseAsync(string chargerId, string reason, CancellationToken ct = default)
        {
            Closed.TrySetResult((chargerId, reason));
            return Task.CompletedTask;
        }
    }
}
