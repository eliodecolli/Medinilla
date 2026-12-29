using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Net.WebSockets;
using System.Text;

namespace Medinilla.Gateway.Tests;

public class ChargerSocketShould
{
    private const string TEST_CLIENT_ID = "TEST-CHARGER-001";
    private const string TEST_PROTOCOL = "ocpp2.0.1";

    private readonly FakeChargerIngress _ingress = new();
    private readonly FakeMessageQueue _queue = new();
    private readonly ConnectionRegistry _registry;

    public ChargerSocketShould()
    {
        _registry = new ConnectionRegistry(NullLogger<ConnectionRegistry>.Instance);
    }

    private ChargerSocket CreateSocket(IOcppMessageQueue? queue = null) =>
        new(NullLogger<ChargerSocket>.Instance, _ingress, _registry, queue ?? _queue);

    private sealed record StartedSocket(
        ChargerSocket Socket,
        OpenWebSocket Ws,
        Task Consume,
        System.Collections.Concurrent.ConcurrentQueue<byte[]> Sent);

    private async Task<StartedSocket> StartConsumeAsync(ChargerSocket socket, string clientId = TEST_CLIENT_ID)
    {
        var ws = new OpenWebSocket();
        var sent = TestWebSocket.WireSendCapture(ws.Mock);
        var consume = socket.Consume(ws.Mock.Object, clientId, TEST_PROTOCOL);
        await _ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));
        return new StartedSocket(socket, ws, consume, sent);
    }

    // ================================================================
    // Constructor validation
    // ================================================================

    [Fact]
    public void ThrowOnNullLogger()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ChargerSocket(null!, _ingress, _registry, _queue));
    }

    [Fact]
    public void ThrowOnNullIngress()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ChargerSocket(NullLogger<ChargerSocket>.Instance, null!, _registry, _queue));
    }

    [Fact]
    public void ThrowOnNullRegistry()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ChargerSocket(NullLogger<ChargerSocket>.Instance, _ingress, null!, _queue));
    }

    [Fact]
    public void ThrowOnNullQueue()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ChargerSocket(NullLogger<ChargerSocket>.Instance, _ingress, _registry, null!));
    }

    // ================================================================
    // Consume argument validation
    // ================================================================

    [Fact]
    public async Task ThrowOnNullWebSocket()
    {
        await using var socket = CreateSocket();
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => socket.Consume(null!, TEST_CLIENT_ID, TEST_PROTOCOL));
    }

    [Fact]
    public async Task ThrowOnNullClientIdentifier()
    {
        var wsMock = new Mock<WebSocket>();
        await using var socket = CreateSocket();
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => socket.Consume(wsMock.Object, null!, TEST_PROTOCOL));
    }

    [Fact]
    public async Task ThrowOnNullProtocol()
    {
        var wsMock = new Mock<WebSocket>();
        await using var socket = CreateSocket();
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => socket.Consume(wsMock.Object, TEST_CLIENT_ID, null!));
    }

    [Fact]
    public async Task ThrowWhenConsumedAfterDispose()
    {
        var wsMock = new Mock<WebSocket>();
        var socket = CreateSocket();
        await socket.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => socket.Consume(wsMock.Object, TEST_CLIENT_ID, TEST_PROTOCOL));
    }

    // ================================================================
    // Lifecycle
    // ================================================================

    [Fact]
    public async Task DisposeIdempotently()
    {
        var socket = CreateSocket();
        await socket.DisposeAsync();
        await socket.DisposeAsync();
    }

    [Fact]
    public async Task CloseWebSocketOnDispose()
    {
        var wsMock = TestWebSocket.CreateClosingMock();
        await using var socket = CreateSocket();
        await socket.Consume(wsMock.Object, TEST_CLIENT_ID, TEST_PROTOCOL);
        await socket.DisposeAsync();

        wsMock.Verify(ws => ws.CloseAsync(
            WebSocketCloseStatus.NormalClosure,
            "Service disposing",
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task DisconnectOnceEvenWhenConsumeEndsAndSocketIsDisposed()
    {
        var socket = CreateSocket();
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        ws.PushClose();
        await consume;
        await socket.DisposeAsync();

        Assert.Single(_ingress.Disconnects);
    }

    // A charger that never connected must not touch the registry or call disconnect.
    [Fact]
    public async Task NotDisconnectWhenNeverStarted()
    {
        var socket = CreateSocket();
        await socket.DisposeAsync();

        Assert.Empty(_ingress.Disconnects);
        Assert.Empty(_ingress.Connects);
    }

    // Two sockets for the same charger must never share an id.
    [Fact]
    public async Task UseADistinctConnectionIdPerSocket()
    {
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var socket = CreateSocket();
            await socket.Consume(TestWebSocket.CreateClosingMock().Object, TEST_CLIENT_ID, TEST_PROTOCOL);
            await socket.DisposeAsync();
        }

        Assert.Equal(2, _ingress.Connects.Select(s => s.ConnectionId).Distinct().Count());
    }

    [Fact]
    public async Task HandleWebSocketExceptionDuringReceive()
    {
        var socketClosed = false;
        var wsMock = new Mock<WebSocket>();
        // After the exception, State switches to Closed so the main loop exits.
        wsMock.Setup(ws => ws.State)
            .Returns(() => socketClosed ? WebSocketState.Closed : WebSocketState.Open);
        wsMock.Setup(ws => ws.ReceiveAsync(
                It.IsAny<ArraySegment<byte>>(),
                It.IsAny<CancellationToken>()))
            .Returns<ArraySegment<byte>, CancellationToken>((_, _) =>
            {
                socketClosed = true;
                return Task.FromException<WebSocketReceiveResult>(
                    new WebSocketException("Connection lost"));
            });
        wsMock.Setup(ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await using var socket = CreateSocket();
        await socket.Consume(wsMock.Object, TEST_CLIENT_ID, TEST_PROTOCOL);

        Assert.Empty(_ingress.Frames);
        Assert.Single(_ingress.Disconnects);
    }

    // ================================================================
    // Connection events
    // ================================================================

    // Core learns the charger exists only after the connection is registered.
    [Fact]
    public async Task ConnectCalledAfterRegistration()
    {
        var registeredDuringConnect = false;
        _ingress.OnConnectAsync = async session =>
        {
            registeredDuringConnect = await _registry.SendAsync(
                session.ChargerId, session.ConnectionId, [1, 2, 3]);
        };

        await using var socket = CreateSocket();
        var (_, ws, consume, sent) = await StartConsumeAsync(socket);

        Assert.True(registeredDuringConnect);
        Assert.Equal([1, 2, 3], Assert.Single(sent));

        ws.PushClose();
        await consume;
    }

    // Core must see the connection gone before it decides whether to un-boot the charger.
    [Fact]
    public async Task DisconnectCalledAfterRemoval()
    {
        var registeredDuringDisconnect = true;
        _ingress.OnDisconnectAsync = async session =>
        {
            registeredDuringDisconnect = await _registry.SendAsync(
                session.ChargerId, session.ConnectionId, [1, 2, 3]);
        };

        var socket = CreateSocket();
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        ws.PushClose();
        await consume;
        await socket.DisposeAsync();

        Assert.Single(_ingress.Disconnects);
        Assert.False(registeredDuringDisconnect);
    }

    [Fact]
    public async Task ConnectUsesTheSameSessionForTheLifeOfTheSocket()
    {
        var socket = CreateSocket();
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        var connect = Assert.Single(_ingress.Connects);
        Assert.Equal(TEST_CLIENT_ID, connect.ChargerId);
        Assert.Equal(TEST_PROTOCOL, connect.Protocol);

        ws.Push(Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]"));
        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 1, "first frame forwarded");
        ws.Push(Encoding.UTF8.GetBytes("[2,\"req-2\",\"BootNotification\",{}]"));
        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 2, "second frame forwarded");

        Assert.All(_ingress.Frames, frame => Assert.Equal(connect, frame.Session));

        ws.PushClose();
        await consume;
        await socket.DisposeAsync();

        Assert.Equal(connect, Assert.Single(_ingress.Disconnects));
    }

    [Fact]
    public async Task LogAndDropFrameWhenForwardingThrows()
    {
        _ingress.ThrowOnFrame = true;
        var socket = CreateSocket();
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        ws.Push(Encoding.UTF8.GetBytes("first"));
        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 1, "first frame attempted");
        ws.Push(Encoding.UTF8.GetBytes("second"));
        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 2, "second frame attempted");

        ws.PushClose();
        await consume;

        Assert.Equal(2, _ingress.Frames.Count);
    }

    // ================================================================
    // Ingress
    // ================================================================

    // The gateway is a bridge: every complete message goes to the ingress unchanged.
    [Fact]
    public async Task ForwardEachCompleteMessageAsOneFrame()
    {
        await using var socket = CreateSocket();
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        var first = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");
        var second = Encoding.UTF8.GetBytes("[3,\"out-1\",{}]");
        ws.Push(first);
        ws.Push(second);

        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 2, "both frames forwarded");

        Assert.Equal(first, _ingress.Frames[0].Frame);
        Assert.Equal(second, _ingress.Frames[1].Frame);
        Assert.All(_ingress.Frames, frame =>
        {
            Assert.Equal(TEST_CLIENT_ID, frame.Session.ChargerId);
            Assert.Equal(_ingress.Connects.Single().ConnectionId, frame.Session.ConnectionId);
        });

        ws.PushClose();
        await consume;
    }

    // The gateway never parses OCPP, so garbage is forwarded untouched rather than dropped.
    [Fact]
    public async Task ForwardUnparseableMessage()
    {
        await using var socket = CreateSocket();
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        var raw = Encoding.UTF8.GetBytes("not-a-valid-ocpp-message");
        ws.Push(raw);

        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 1, "frame forwarded");

        Assert.Equal(raw, Assert.Single(_ingress.Frames).Frame);

        ws.PushClose();
        await consume;
    }

    // A single OCPP message may arrive split across several websocket frames.
    [Fact]
    public async Task AssembleFragmentsIntoOneFrame()
    {
        await using var socket = CreateSocket();
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        var raw = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");
        ws.PushFragments(raw[..10], raw[10..25], raw[25..]);

        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 1, "fragment forwarded");

        Assert.Equal(raw, Assert.Single(_ingress.Frames).Frame);

        ws.PushClose();
        await consume;
    }

    [Fact]
    public async Task RouteReceivedFrameThroughQueueAndApplyActions()
    {
        var toCore = Encoding.UTF8.GetBytes("to-core");
        var toCharger = Encoding.UTF8.GetBytes("to-charger");
        var queue = new FakeMessageQueue
        {
            OnFromCharger = _ => new OcppQueueActions([toCore], [toCharger]),
        };
        await using var socket = CreateSocket(queue);
        var (_, ws, consume, sent) = await StartConsumeAsync(socket);
        var incoming = Encoding.UTF8.GetBytes("incoming");

        ws.Push(incoming);
        await TestWebSocket.UntilAsync(
            () => _ingress.Frames.Count == 1 && sent.Count == 1,
            "queue actions applied");

        Assert.Equal(incoming, Assert.Single(queue.FromChargerFrames));
        Assert.Equal(toCore, Assert.Single(_ingress.Frames).Frame);
        Assert.Equal(toCharger, Assert.Single(sent));

        ws.PushClose();
        await consume;
    }

    [Fact]
    public async Task RouteDeliveryThroughQueueAndApplyActions()
    {
        var toCore = Encoding.UTF8.GetBytes("to-core");
        var toCharger = Encoding.UTF8.GetBytes("to-charger");
        var queue = new FakeMessageQueue
        {
            OnFromCore = _ => new OcppQueueActions([toCore], [toCharger]),
        };
        await using var socket = CreateSocket(queue);
        var (_, ws, consume, sent) = await StartConsumeAsync(socket);
        var delivery = Encoding.UTF8.GetBytes("delivery");

        Assert.True(await socket.WriteAsync(delivery));

        Assert.Equal(delivery, Assert.Single(queue.FromCoreFrames));
        Assert.Equal(toCore, Assert.Single(_ingress.Frames).Frame);
        Assert.Equal(toCharger, Assert.Single(sent));

        ws.PushClose();
        await consume;
    }

    [Fact]
    public async Task ReturnTrueWhenDeliveryIsBuffered()
    {
        var queue = new FakeMessageQueue
        {
            OnFromCore = _ => OcppQueueActions.None,
        };
        await using var socket = CreateSocket(queue);
        var (_, ws, consume, sent) = await StartConsumeAsync(socket);
        var delivery = Encoding.UTF8.GetBytes("buffered");

        Assert.True(await socket.WriteAsync(delivery));

        Assert.Equal(delivery, Assert.Single(queue.FromCoreFrames));
        Assert.Empty(_ingress.Frames);
        Assert.Empty(sent);

        ws.PushClose();
        await consume;
    }

    [Fact]
    public async Task ApplyCloseFramesBeforeDisconnect()
    {
        var closeFrame = Encoding.UTF8.GetBytes("close-error");
        var queue = new FakeMessageQueue
        {
            OnClose = () => new OcppQueueActions([closeFrame], []),
        };
        var socket = CreateSocket(queue);
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        ws.PushClose();
        await consume;
        await socket.DisposeAsync();

        Assert.Equal(1, queue.CloseCalls);
        Assert.Equal(closeFrame, Assert.Single(_ingress.Frames).Frame);
        Assert.Single(_ingress.Disconnects);
        var events = _ingress.Events.ToList();
        var frameIndex = events.IndexOf("frame");
        var disconnectIndex = events.IndexOf("disconnect");
        Assert.True(frameIndex >= 0);
        Assert.True(disconnectIndex > frameIndex);
    }

    [Fact]
    public async Task ApplySweepActionsWhileConsuming()
    {
        var sweepFrame = Encoding.UTF8.GetBytes("sweep-frame");
        var gate = new object();
        var swept = false;
        var queue = new FakeMessageQueue
        {
            SweepInterval = TimeSpan.FromMilliseconds(20),
            OnSweep = () =>
            {
                lock (gate)
                {
                    if (swept)
                    {
                        return OcppQueueActions.None;
                    }

                    swept = true;
                    return new OcppQueueActions([sweepFrame], []);
                }
            },
        };
        await using var socket = CreateSocket(queue);
        var (_, ws, consume, _) = await StartConsumeAsync(socket);

        await TestWebSocket.UntilAsync(() => _ingress.Frames.Count == 1, "sweep action applied");

        Assert.True(queue.SweepCalls >= 1);
        Assert.Equal(sweepFrame, Assert.Single(_ingress.Frames).Frame);

        ws.PushClose();
        await consume;
    }
}

