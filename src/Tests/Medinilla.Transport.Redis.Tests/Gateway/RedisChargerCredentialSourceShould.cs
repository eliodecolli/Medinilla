using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Credentials;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using System.Text;
using ChargerCredentialRecord = Medinilla.Core.Abstractions.Security.ChargerCredentialRecord;
using ProtoLookupStatus = Medinilla.Transport.Redis.Comms.CredentialLookupStatus;

namespace Medinilla.Transport.Redis.Tests.Gateway;

public class RedisChargerCredentialSourceShould
{
    private const string CHARGER = "station-1";
    private const string ROUTING_KEY = "medinilla.ws.test.response";
    private static readonly ChargerCredentialRecord Record =
        ChargerCredentialHasher.Create(Encoding.UTF8.GetBytes("0123456789abcdef"), version: 1);

    private readonly FakeCache _cache = new();
    private readonly FakePublisher _publisher = new();
    private readonly CredentialRequestTracker _tracker = new();

    private RedisChargerCredentialSource CreateSource(
        TimeProvider? time = null,
        RedisTransportOptions? options = null) =>
        new(_cache,
            _publisher,
            new FixedInstanceIdentifier(ROUTING_KEY),
            _tracker,
            options ?? new RedisTransportOptions(),
            time ?? TimeProvider.System,
            NullLogger<RedisChargerCredentialSource>.Instance);

    private ChargerCredentialRequest PublishedRequest(int index = 0)
    {
        var (channel, payload) = _publisher.Sent[index];
        Assert.Equal(new RedisTransportOptions().WorkQueue, channel);
        var envelope = QueuedMessageRequest.Parser.ParseFrom(payload);
        Assert.Equal(CHARGER, envelope.ClientIdentifier);
        Assert.Equal(ROUTING_KEY, envelope.RoutingKey);
        return envelope.CredentialRequest;
    }

    [Fact]
    public async Task ReturnACachedRecordWithoutAskingCore()
    {
        _cache.Handler = (_, _) => Task.FromResult<ChargerCredentialRecord?>(Record);

        var result = await CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);

        Assert.Equal(ChargerCredentialLookupStatus.Found, result.Status);
        Assert.Same(Record, result.Record);
        Assert.Empty(_publisher.Sent);
    }

    [Fact]
    public async Task AskCoreWhenRefreshSkipsTheCache()
    {
        _cache.Handler = (_, _) => Task.FromResult<ChargerCredentialRecord?>(Record);
        var updated = new ChargerCredentialRecord(2, false, [1], [2], 10);
        var pending = CreateSource().GetAsync(CHARGER, refresh: true, CancellationToken.None);

        Assert.Equal(0, _cache.Calls);
        var request = PublishedRequest();
        Assert.True(request.Refresh);
        Assert.True(_tracker.Complete(new ChargerCredentialReply
        {
            RequestId = request.RequestId,
            Status = ProtoLookupStatus.Found,
            Record = updated.ToProto(),
        }));

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChargerCredentialLookupStatus.Found, result.Status);
        Assert.Equal(2, result.Record!.Version);
    }

    [Fact]
    public async Task ShareOneRequestBetweenConcurrentLookupsOfTheSameCharger()
    {
        var first = CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);
        var second = CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);

        var request = Assert.Single(_publisher.Sent);
        var envelope = QueuedMessageRequest.Parser.ParseFrom(request.Payload);
        _tracker.Complete(new ChargerCredentialReply
        {
            RequestId = envelope.CredentialRequest.RequestId,
            Status = ProtoLookupStatus.Found,
            Record = Record.ToProto(),
        });

        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(results, result => Assert.Equal(ChargerCredentialLookupStatus.Found, result.Status));
        Assert.All(results, result => Assert.Equal(1, result.Record!.Version));
        Assert.Single(_publisher.Sent);
    }

    [Fact]
    public async Task MatchTheReplyByRequestIdAndIgnoreOtherIds()
    {
        var pending = CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);
        var request = PublishedRequest();

        Assert.False(_tracker.Complete(new ChargerCredentialReply
        {
            RequestId = "someone-else",
            Status = ProtoLookupStatus.Unavailable,
        }));
        Assert.False(pending.IsCompleted);

        Assert.True(_tracker.Complete(new ChargerCredentialReply
        {
            RequestId = request.RequestId,
            Status = ProtoLookupStatus.Found,
            Record = Record.ToProto(),
        }));

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChargerCredentialLookupStatus.Found, result.Status);
    }

    [Fact]
    public async Task ReturnUnavailableOnTimeoutAndIgnoreALateReply()
    {
        var time = new FakeTimeProvider();
        var source = CreateSource(
            time,
            new RedisTransportOptions { CredentialRequestTimeout = TimeSpan.FromSeconds(3) });

        var first = source.GetAsync(CHARGER, refresh: false, CancellationToken.None);
        var firstRequest = PublishedRequest();
        time.Advance(TimeSpan.FromSeconds(3));

        var timedOut = await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChargerCredentialLookupStatus.Unavailable, timedOut.Status);
        Assert.False(_tracker.Complete(new ChargerCredentialReply
        {
            RequestId = firstRequest.RequestId,
            Status = ProtoLookupStatus.Found,
            Record = Record.ToProto(),
        }));

        var second = source.GetAsync(CHARGER, refresh: false, CancellationToken.None);
        var secondRequest = PublishedRequest(1);
        Assert.NotEqual(firstRequest.RequestId, secondRequest.RequestId);

        Assert.False(_tracker.Complete(new ChargerCredentialReply
        {
            RequestId = firstRequest.RequestId,
            Status = ProtoLookupStatus.Found,
            Record = Record.ToProto(),
        }));
        Assert.False(second.IsCompleted);

        _tracker.Complete(new ChargerCredentialReply
        {
            RequestId = secondRequest.RequestId,
            Status = ProtoLookupStatus.Found,
            Record = (Record with { Version = 3 }).ToProto(),
        });
        var result = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, result.Record!.Version);
    }

    [Fact]
    public async Task ReturnUnavailableWhenTheCacheReadFails()
    {
        _cache.Handler = (_, _) => throw new InvalidOperationException("redis down");

        var result = await CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);

        Assert.Equal(ChargerCredentialLookupStatus.Unavailable, result.Status);
        Assert.Empty(_publisher.Sent);
    }

    [Fact]
    public async Task ReturnUnavailableWhenCoreRepliesUnavailable()
    {
        var pending = CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);
        var request = PublishedRequest();

        _tracker.Complete(new ChargerCredentialReply
        {
            RequestId = request.RequestId,
            Status = ProtoLookupStatus.Unavailable,
        });

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChargerCredentialLookupStatus.Unavailable, result.Status);
        Assert.Null(result.Record);
    }

    [Fact]
    public async Task ReturnUnavailableAndRemoveThePendingRequestWhenPublishingFails()
    {
        _publisher.OnPublish = (_, _, _) => throw new InvalidOperationException("redis down");

        var result = await CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);
        Assert.Equal(ChargerCredentialLookupStatus.Unavailable, result.Status);

        _publisher.OnPublish = null;
        var retry = CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);
        var request = PublishedRequest(1);
        _tracker.Complete(new ChargerCredentialReply
        {
            RequestId = request.RequestId,
            Status = ProtoLookupStatus.Found,
            Record = Record.ToProto(),
        });

        var retried = await retry.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChargerCredentialLookupStatus.Found, retried.Status);
        Assert.Equal(2, _publisher.Sent.Count);
    }

    [Fact]
    public async Task KeepTheSharedRequestWhenTheFirstWaiterDisconnects()
    {
        var sending = new TaskCompletionSource();
        _publisher.OnPublish = (_, _, ct) => sending.Task.WaitAsync(ct);
        using var firstConnection = new CancellationTokenSource();
        var first = CreateSource().GetAsync(CHARGER, refresh: false, firstConnection.Token);
        var second = CreateSource().GetAsync(CHARGER, refresh: false, CancellationToken.None);

        await firstConnection.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        sending.SetResult();
        _tracker.Complete(new ChargerCredentialReply
        {
            RequestId = PublishedRequest().RequestId,
            Status = ProtoLookupStatus.Found,
            Record = Record.ToProto(),
        });

        var result = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChargerCredentialLookupStatus.Found, result.Status);
        Assert.Single(_publisher.Sent);
    }

    [Fact]
    public async Task RefuseNewLookupsWithoutAskingCoreWhenTooManyAreWaiting()
    {
        using var connections = new CancellationTokenSource();
        var source = CreateSource(new FakeTimeProvider());
        var waiting = Enumerable.Range(0, CredentialRequestTracker.MaxPending)
            .Select(i => source.GetAsync($"stranger-{i}", refresh: false, connections.Token))
            .ToList();

        var refused = await source.GetAsync(CHARGER, refresh: false, CancellationToken.None);

        Assert.Equal(ChargerCredentialLookupStatus.Unavailable, refused.Status);
        Assert.Equal(CredentialRequestTracker.MaxPending, _publisher.Sent.Count);

        await connections.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(waiting));
        _ = source.GetAsync(CHARGER, refresh: false, CancellationToken.None);
        Assert.Equal(CredentialRequestTracker.MaxPending + 1, _publisher.Sent.Count);
    }

    private sealed class FakeCache : IChargerCredentialCacheReader
    {
        private int _calls;

        public Func<string, CancellationToken, Task<ChargerCredentialRecord?>> Handler { get; set; } =
            (_, _) => Task.FromResult<ChargerCredentialRecord?>(null);

        public int Calls => Volatile.Read(ref _calls);

        public Task<ChargerCredentialRecord?> GetAsync(string chargerId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            return Handler(chargerId, ct);
        }
    }

    private sealed class FakePublisher : IMessagePublisher
    {
        private readonly Lock _lock = new();
        private readonly List<(string Channel, byte[] Payload)> _sent = [];

        public Func<string, byte[], CancellationToken, Task>? OnPublish { get; set; }

        public IReadOnlyList<(string Channel, byte[] Payload)> Sent
        {
            get { lock (_lock) return _sent.ToList(); }
        }

        public async Task PublishAsync(string channel, byte[] payload, CancellationToken ct = default)
        {
            lock (_lock)
            {
                _sent.Add((channel, payload));
            }

            if (OnPublish is not null)
            {
                await OnPublish(channel, payload, ct);
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class FixedInstanceIdentifier(string routingKey) : IInstanceIdentifier
    {
        public string InstanceId { get; } = "test";
        public string RoutingKey { get; } = routingKey;
    }
}
