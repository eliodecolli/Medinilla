using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Text;

namespace Medinilla.Gateway.Tests;

public class ConnectionRegistryShould
{
    private const string TEST_CLIENT_ID = "TEST-CHARGER-001";
    private const string TEST_PROTOCOL = "ocpp2.0.1";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(1730000000123L);

    private readonly ConnectionRegistry _registry =
        new(NullLogger<ConnectionRegistry>.Instance);

    private sealed record StartedSocket(
        ChargerSocket Socket,
        ChargerSession Session,
        OpenWebSocket Ws,
        Task Consume,
        ConcurrentQueue<byte[]> Sent);

    private async Task<StartedSocket> StartSocketAsync(string clientId = TEST_CLIENT_ID)
    {
        var ingress = new FakeChargerIngress();
        var socket = new ChargerSocket(
            NullLogger<ChargerSocket>.Instance,
            ingress,
            _registry,
            new FakeTimeProvider(Now));
        var ws = new OpenWebSocket();
        var sent = TestWebSocket.WireSendCapture(ws.Mock);
        var consume = socket.Consume(ws.Mock.Object, clientId, TEST_PROTOCOL);
        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));
        return new StartedSocket(socket, Assert.Single(ingress.Connects), ws, consume, sent);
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
}
