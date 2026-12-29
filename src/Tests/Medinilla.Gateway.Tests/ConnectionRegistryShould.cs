using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace Medinilla.Gateway.Tests;

public class ConnectionRegistryShould
{
    private const string TEST_CLIENT_ID = "TEST-CHARGER-001";
    private const string TEST_PROTOCOL = "ocpp2.0.1";

    private readonly ConnectionRegistry _registry =
        new(NullLogger<ConnectionRegistry>.Instance);

    private sealed record StartedSocket(
        ChargerSocket Socket,
        ChargerSession Session,
        FakeChargerIngress Ingress,
        OpenWebSocket Ws,
        Task Consume,
        ConcurrentQueue<byte[]> Sent);

    private async Task<StartedSocket> StartSocketAsync(
        string clientId = TEST_CLIENT_ID,
        int? credentialVersion = null,
        ConnectionRegistry? registry = null)
    {
        var ingress = new FakeChargerIngress();
        var socket = new ChargerSocket(
            NullLogger<ChargerSocket>.Instance,
            ingress,
            registry ?? _registry,
            new FakeMessageQueue());
        var ws = new OpenWebSocket();
        var sent = TestWebSocket.WireSendCapture(ws.Mock);
        var consume = socket.Consume(ws.Mock.Object, clientId, TEST_PROTOCOL, credentialVersion);
        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));
        return new StartedSocket(socket, Assert.Single(ingress.Connects), ingress, ws, consume, sent);
    }

    private static async Task StopAsync(StartedSocket started)
    {
        started.Ws.PushClose();
        await started.Consume;
        await started.Socket.DisposeAsync();
    }

    [Fact]
    public async Task WriteWhenTheConnectionMatches()
    {
        var started = await StartSocketAsync();

        var delivered = await _registry.SendAsync(
            TEST_CLIENT_ID, started.Session.ConnectionId, Encoding.UTF8.GetBytes("hello"));

        Assert.True(delivered);
        Assert.Equal("hello", Encoding.UTF8.GetString(Assert.Single(started.Sent)));

        await StopAsync(started);
    }

    [Fact]
    public async Task DropWhenTheConnectionDoesNotMatch()
    {
        var started = await StartSocketAsync();

        var delivered = await _registry.SendAsync(
            TEST_CLIENT_ID, Guid.NewGuid().ToString(), Encoding.UTF8.GetBytes("stale"));

        Assert.False(delivered);
        Assert.Empty(started.Sent);

        await StopAsync(started);
    }

    [Fact]
    public async Task DropWhenThereIsNoEntry()
    {
        var delivered = await _registry.SendAsync(
            TEST_CLIENT_ID, Guid.NewGuid().ToString(), Encoding.UTF8.GetBytes("nobody"));

        Assert.False(delivered);
    }

    [Fact]
    public async Task WriteEveryMatchingDelivery()
    {
        var started = await StartSocketAsync();

        var first = await _registry.SendAsync(
            TEST_CLIENT_ID, started.Session.ConnectionId, Encoding.UTF8.GetBytes("first"));
        var second = await _registry.SendAsync(
            TEST_CLIENT_ID, started.Session.ConnectionId, Encoding.UTF8.GetBytes("second"));

        Assert.True(first);
        Assert.True(second);
        Assert.Equal("first", Encoding.UTF8.GetString(started.Sent.ElementAt(0)));
        Assert.Equal("second", Encoding.UTF8.GetString(started.Sent.ElementAt(1)));

        await StopAsync(started);
    }

    [Fact]
    public async Task LastRegistrationWins()
    {
        var first = await StartSocketAsync();
        var second = await StartSocketAsync();

        var toSecond = await _registry.SendAsync(
            TEST_CLIENT_ID, second.Session.ConnectionId, Encoding.UTF8.GetBytes("live"));
        var toFirst = await _registry.SendAsync(
            TEST_CLIENT_ID, first.Session.ConnectionId, Encoding.UTF8.GetBytes("stale"));

        Assert.True(toSecond);
        Assert.False(toFirst);
        Assert.Equal("live", Encoding.UTF8.GetString(Assert.Single(second.Sent)));
        Assert.Empty(first.Sent);

        await StopAsync(first);
        await StopAsync(second);
    }

    [Fact]
    public async Task StaleRemoveDoesNotEvictSuccessor()
    {
        var first = await StartSocketAsync();
        var second = await StartSocketAsync();

        _registry.Remove(TEST_CLIENT_ID, first.Session.ConnectionId);

        var toSecond = await _registry.SendAsync(
            TEST_CLIENT_ID, second.Session.ConnectionId, Encoding.UTF8.GetBytes("live"));
        var toFirst = await _registry.SendAsync(
            TEST_CLIENT_ID, first.Session.ConnectionId, Encoding.UTF8.GetBytes("stale"));

        Assert.True(toSecond);
        Assert.False(toFirst);
        Assert.Equal("live", Encoding.UTF8.GetString(Assert.Single(second.Sent)));

        await StopAsync(first);
        await StopAsync(second);
    }

    [Fact]
    public async Task CloseTheSupersededConnectionWhenANewConnectionRegisters()
    {
        var first = await StartSocketAsync();
        var second = await StartSocketAsync();

        await first.Consume.WaitAsync(TimeSpan.FromSeconds(5));
        await StopAsync(first);

        Assert.Single(first.Ingress.Disconnects);
        first.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Superseded by a new connection",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        Assert.True(await _registry.SendAsync(
            TEST_CLIENT_ID, second.Session.ConnectionId, Encoding.UTF8.GetBytes("live")));

        await StopAsync(second);
    }

    [Fact]
    public async Task AbortAChargerThatNeverAnswersTheClose()
    {
        var started = await StartSocketAsync();
        started.Socket.CloseTimeout = TimeSpan.FromMilliseconds(50);
        started.Ws.Mock.Setup(ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((WebSocketCloseStatus _, string? _, CancellationToken ct) => Task.Delay(Timeout.Infinite, ct));

        await _registry.CloseAsync(TEST_CLIENT_ID, "Credential revoked").WaitAsync(TimeSpan.FromSeconds(5));
        await started.Consume.WaitAsync(TimeSpan.FromSeconds(5));

        started.Ws.Mock.Verify(ws => ws.Abort(), Times.Once);
        Assert.Single(started.Ingress.Disconnects);
        await started.Socket.DisposeAsync();
    }

    [Fact]
    public async Task KeepConnectionsThatUsedTheCurrentKeyVersionAndCloseTheOlderOnes()
    {
        var oldGateway = new ConnectionRegistry(NullLogger<ConnectionRegistry>.Instance);
        var newGateway = new ConnectionRegistry(NullLogger<ConnectionRegistry>.Instance);
        var old = await StartSocketAsync(credentialVersion: 1, registry: oldGateway);
        var current = await StartSocketAsync(credentialVersion: 2, registry: newGateway);

        await oldGateway.CloseAsync(TEST_CLIENT_ID, "Credential changed", keepCredentialKeyVersion: 2);
        await newGateway.CloseAsync(TEST_CLIENT_ID, "Credential changed", keepCredentialKeyVersion: 2);
        await old.Consume.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(80);

        Assert.Single(old.Ingress.Disconnects);
        old.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Credential changed",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        Assert.False(current.Consume.IsCompleted);
        Assert.Empty(current.Ingress.Disconnects);

        await current.Socket.DisposeAsync();
        await old.Socket.DisposeAsync();
    }

    [Fact]
    public async Task KeepAConnectionThatUsesANewerKeyWhenALateMessageNamesAnOlderOne()
    {
        var newer = await StartSocketAsync(credentialVersion: 4);

        await _registry.CloseAsync(TEST_CLIENT_ID, "Credential changed", keepCredentialKeyVersion: 3);

        Assert.False(newer.Consume.IsCompleted);
        newer.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        await newer.Socket.DisposeAsync();
    }

    [Fact]
    public async Task CloseEveryConnectionOfOnlyTheRequestedCharger()
    {
        var charger = await StartSocketAsync("charger-1");
        var other = await StartSocketAsync("charger-2");

        await _registry.CloseAsync("charger-1", "Credential revoked");
        await charger.Consume.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(charger.Ingress.Disconnects);
        charger.Ws.Mock.Verify(
            ws => ws.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Credential revoked",
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        Assert.False(other.Consume.IsCompleted);
        Assert.True(await _registry.SendAsync(
            "charger-2", other.Session.ConnectionId, Encoding.UTF8.GetBytes("still-live")));

        await StopAsync(charger);
        await StopAsync(other);
    }
}
