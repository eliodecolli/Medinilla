using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Net.WebSockets;

namespace Medinilla.Gateway.Tests;

public class ChargerSocketRecheckShould
{
    private const string ChargerId = "station-1";
    private const string Protocol = "ocpp2.0.1";
    private static readonly byte[] Password = System.Text.Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly ChargerCredentialRecord ValidRecord =
        ChargerCredentialHasher.Create(Password, version: 1);

    private sealed record Started(
        ChargerSocket Socket,
        ConnectionRegistry Registry,
        FakeChargerIngress Ingress,
        OpenWebSocket Ws,
        Task Consume,
        ServiceProvider Provider);

    private static async Task<Started> StartAsync(
        FakeChargerCredentialSource source,
        int? credentialVersion,
        TimeSpan interval,
        ListLogger<ChargerSocket>? logger = null)
    {
        var services = new ServiceCollection();
        services.AddScoped<IChargerCredentialSource>(_ => source);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var registry = new ConnectionRegistry(NullLogger<ConnectionRegistry>.Instance);
        var ingress = new FakeChargerIngress();
        var socket = new ChargerSocket(
            logger ?? new ListLogger<ChargerSocket>(),
            ingress,
            registry,
            new FakeMessageQueue(),
            provider.GetRequiredService<IServiceScopeFactory>())
        {
            RecheckInterval = interval,
        };

        var ws = new OpenWebSocket();
        TestWebSocket.WireSendCapture(ws.Mock);
        var consume = socket.Consume(ws.Mock.Object, ChargerId, Protocol, credentialVersion);
        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));
        return new Started(socket, registry, ingress, ws, consume, provider);
    }

    private static async Task StopAsync(Started started)
    {
        started.Ws.PushClose();
        try
        {
            await started.Consume;
        }
        catch (OperationCanceledException)
        {
        }
        await started.Socket.DisposeAsync();
        started.Provider.Dispose();
    }

    [Fact]
    public async Task RecheckRightAfterRegistrationAndCloseOnANewerKeyVersion()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(
                ValidRecord with { Version = 2, KeyVersion = 2 }),
        };
        var started = await StartAsync(source, credentialVersion: 1, interval: TimeSpan.FromHours(1));

        await started.Consume.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(started.Ingress.Disconnects);
        Assert.True(source.Calls.Count >= 1);
        started.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Credential changed",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);

        await started.Socket.DisposeAsync();
        started.Provider.Dispose();
    }

    [Fact]
    public async Task CloseTheConnectionWhenTheCredentialIsRevokedOnAPeriodicRecheck()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var started = await StartAsync(
            source,
            credentialVersion: 1,
            interval: TimeSpan.FromMilliseconds(20));
        await TestWebSocket.UntilAsync(() => source.Calls.Count >= 1, "initial recheck");
        Assert.False(started.Consume.IsCompleted);

        source.Handler = (_, _) => ChargerCredentialLookupResult.Found(
            ValidRecord with { Version = 2, Revoked = true, Hash = [] });

        await started.Consume.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(started.Ingress.Disconnects);
        started.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Credential revoked",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);

        await started.Socket.DisposeAsync();
        started.Provider.Dispose();
    }

    [Fact]
    public async Task CloseTheConnectionWhenThePasswordChangesOnAPeriodicRecheck()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var started = await StartAsync(
            source,
            credentialVersion: 1,
            interval: TimeSpan.FromMilliseconds(20));
        await TestWebSocket.UntilAsync(() => source.Calls.Count >= 1, "initial recheck");
        Assert.False(started.Consume.IsCompleted);

        source.Handler = (_, _) => ChargerCredentialLookupResult.Found(
            ValidRecord with { Version = 2, KeyVersion = 2 });

        await started.Consume.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(started.Ingress.Disconnects);
        started.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Credential changed",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);

        await started.Socket.DisposeAsync();
        started.Provider.Dispose();
    }

    [Fact]
    public async Task KeepTheConnectionWhenOnlyTheVersionRisesForARotationStart()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(
                ValidRecord with
                {
                    Version = 2,
                    KeyVersion = 1,
                    PendingKeyVersion = 2,
                    PendingSalt = [1],
                    PendingHash = [2],
                    PendingIterations = 10,
                }),
        };
        var started = await StartAsync(source, credentialVersion: 1, interval: TimeSpan.FromHours(1));

        await TestWebSocket.UntilAsync(() => source.Calls.Count >= 1, "initial recheck");
        await Task.Delay(80);

        Assert.False(started.Consume.IsCompleted);
        Assert.Empty(started.Ingress.Disconnects);

        await StopAsync(started);
    }

    [Fact]
    public async Task KeepTheConnectionThatUsedThePendingKeyWhenItBecomesCurrent()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(
                ValidRecord with { Version = 3, KeyVersion = 2 }),
        };
        var started = await StartAsync(source, credentialVersion: 2, interval: TimeSpan.FromHours(1));

        await TestWebSocket.UntilAsync(() => source.Calls.Count >= 1, "initial recheck");
        await Task.Delay(80);

        Assert.False(started.Consume.IsCompleted);
        Assert.Empty(started.Ingress.Disconnects);

        await StopAsync(started);
    }

    [Fact]
    public async Task CloseTheConnectionThatUsedTheOldKeyAfterPromotion()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(
                ValidRecord with { Version = 3, KeyVersion = 2 }),
        };
        var started = await StartAsync(source, credentialVersion: 1, interval: TimeSpan.FromHours(1));

        await started.Consume.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(started.Ingress.Disconnects);
        started.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Credential changed",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);

        await started.Socket.DisposeAsync();
        started.Provider.Dispose();
    }

    [Fact]
    public async Task KeepTheConnectionWhenThePendingKeyVersionStillMatches()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(
                ValidRecord with
                {
                    Version = 2,
                    KeyVersion = 1,
                    PendingKeyVersion = 2,
                    PendingSalt = [1],
                    PendingHash = [2],
                    PendingIterations = 10,
                }),
        };
        var started = await StartAsync(source, credentialVersion: 2, interval: TimeSpan.FromHours(1));

        await TestWebSocket.UntilAsync(() => source.Calls.Count >= 1, "initial recheck");
        await Task.Delay(80);

        Assert.False(started.Consume.IsCompleted);
        Assert.Empty(started.Ingress.Disconnects);

        await StopAsync(started);
    }

    [Fact]
    public async Task IgnoreAStaleRecordWhoseVersionIsBelowTheConnectionKeyVersion()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(
                ValidRecord with { Version = 2, KeyVersion = 1 }),
        };
        var started = await StartAsync(source, credentialVersion: 3, interval: TimeSpan.FromHours(1));

        await TestWebSocket.UntilAsync(() => source.Calls.Count >= 1, "initial recheck");
        await Task.Delay(80);

        Assert.False(started.Consume.IsCompleted);
        Assert.Empty(started.Ingress.Disconnects);

        await StopAsync(started);
    }

    [Fact]
    public async Task KeepTheConnectionAndLogAWarningWhenTheSourceIsUnavailable()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Unavailable,
        };
        var logger = new ListLogger<ChargerSocket>();
        var started = await StartAsync(
            source,
            credentialVersion: 1,
            interval: TimeSpan.FromMilliseconds(20),
            logger);
        await TestWebSocket.UntilAsync(() => source.Calls.Count >= 2, "periodic recheck");

        Assert.False(started.Consume.IsCompleted);
        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Warning &&
            entry.Message.Contains("Could not recheck credential"));

        await StopAsync(started);
    }

    [Fact]
    public async Task NotRecheckAnonymousConnectionsButStillCloseThemOnRequest()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(
                ValidRecord with { Version = 2, Revoked = true, Hash = [] }),
        };
        var started = await StartAsync(
            source,
            credentialVersion: null,
            interval: TimeSpan.FromMilliseconds(20));

        await Task.Delay(100);
        Assert.Empty(source.Calls);
        Assert.False(started.Consume.IsCompleted);

        await started.Registry.CloseAsync(ChargerId, "revoked");
        await started.Consume.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(started.Ingress.Disconnects);
        started.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "revoked",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);

        await started.Socket.DisposeAsync();
        started.Provider.Dispose();
    }

    [Fact]
    public async Task ResolveTheCredentialSourceFromAFreshScopeForEachRecheck()
    {
        var created = 0;
        var services = new ServiceCollection();
        services.AddScoped<IChargerCredentialSource>(_ =>
        {
            Interlocked.Increment(ref created);
            return new FakeChargerCredentialSource
            {
                Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
            };
        });
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var registry = new ConnectionRegistry(NullLogger<ConnectionRegistry>.Instance);
        var ingress = new FakeChargerIngress();
        var socket = new ChargerSocket(
            new ListLogger<ChargerSocket>(),
            ingress,
            registry,
            new FakeMessageQueue(),
            provider.GetRequiredService<IServiceScopeFactory>())
        {
            RecheckInterval = TimeSpan.FromMilliseconds(20),
        };

        var ws = new OpenWebSocket();
        TestWebSocket.WireSendCapture(ws.Mock);
        var consume = socket.Consume(ws.Mock.Object, ChargerId, Protocol, credentialVersion: 1);
        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));

        await TestWebSocket.UntilAsync(() => Volatile.Read(ref created) >= 2, "two recheck scopes");

        ws.PushClose();
        await consume;
        await socket.DisposeAsync();
        Assert.True(created >= 2);
    }
}
