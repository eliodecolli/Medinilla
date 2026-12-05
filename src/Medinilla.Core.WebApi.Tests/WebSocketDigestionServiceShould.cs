using Google.Protobuf;
using Medinilla.Core.SharedContracts.Comms;
using Medinilla.Core.WebApi.Services;
using Medinilla.RealTime;
using Medinilla.WebApi.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Xunit.Abstractions;

namespace Medinilla.Core.WebApi.Tests;

public class WebSocketDigestionServiceShould : IAsyncLifetime
{
    private readonly ITestOutputHelper _testOutputHelper;

    private readonly Mock<IConfiguration> _configMock;
    private readonly Mock<IConfigurationSection> _commsSectionMock;
    private readonly Mock<ILogger<WebSocketDigestionService>> _loggerMock;
    private readonly Mock<ISender> _senderMock;
    private readonly Mock<ISubscriptionReceiver> _subscriptionMock;
    private readonly Mock<IWebSocketRoutingTable> _routingMock;
    private readonly Mock<IInstanceIdentifier> _instanceMock;
    private readonly Mock<IHostApplicationLifetime> _hostLifetimeMock;

    // Stands in for RedisSubscriptionReceiver's dispatch loop: PushInbound() queues a
    // message, the pump hands it to whatever callback the service subscribed with.
    private readonly ConcurrentQueue<QueuedMessageResponse> _inboundMessages = new();
    private readonly SemaphoreSlim _inboundSemaphore = new(0);
    private readonly CancellationTokenSource _pumpCts = new();
    private Func<QueuedMessageResponse, CancellationToken, Task>? _subscriberCallback;
    private Task? _pump;
    private readonly TaskCompletionSource _subscribed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Everything the service published to the ingress queue, in order.
    private readonly object _gate = new();
    private readonly List<QueuedMessageRequest> _published = new();
    private readonly List<string> _events = new();
    private readonly List<Guid> _registeredIds = new();

    private Guid _connectionId;
    private Guid _subscriberConnectionId;

    private const string TEST_CLIENT_ID = "TEST-CHARGER-001";
    private const string TEST_REQUEST_QUEUE = "test-request-queue";
    private const string TEST_RESPONSE_QUEUE = "medinilla.ws.deadbeef.response";

    public WebSocketDigestionServiceShould(ITestOutputHelper testOutputHelper)
    {
        _testOutputHelper = testOutputHelper;

        _configMock = new Mock<IConfiguration>();
        _commsSectionMock = new Mock<IConfigurationSection>();
        _loggerMock = new Mock<ILogger<WebSocketDigestionService>>();
        _senderMock = new Mock<ISender>();
        _subscriptionMock = new Mock<ISubscriptionReceiver>();
        _routingMock = new Mock<IWebSocketRoutingTable>();
        _instanceMock = new Mock<IInstanceIdentifier>();
        _hostLifetimeMock = new Mock<IHostApplicationLifetime>();

        _commsSectionMock.Setup(s => s["RequestQueue"]).Returns(TEST_REQUEST_QUEUE);
        _configMock.Setup(c => c.GetSection("Comms")).Returns(_commsSectionMock.Object);

        _instanceMock.Setup(i => i.InstanceId).Returns("deadbeef");
        _instanceMock.Setup(i => i.ResponseQueue).Returns(TEST_RESPONSE_QUEUE);

        _hostLifetimeMock.Setup(h => h.ApplicationStopping).Returns(CancellationToken.None);

        _senderMock
            .Setup(s => s.SendAsync(TEST_REQUEST_QUEUE, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], CancellationToken>((_, payload, _) =>
            {
                var request = QueuedMessageRequest.Parser.ParseFrom(payload);
                lock (_gate)
                {
                    _published.Add(request);
                    _events.Add($"send:{request.Payload.MessageType}");
                }
            })
            .Returns(Task.CompletedTask);

        _routingMock
            .Setup(r => r.RegisterAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, CancellationToken>((clientId, id, queue, _) =>
            {
                _connectionId = id;
                lock (_gate)
                {
                    _registeredIds.Add(id);
                    _events.Add($"register:{clientId}:{queue}");
                }
            })
            .Returns(Task.CompletedTask);
        _routingMock
            .Setup(r => r.UnregisterAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, CancellationToken>((_, _, _) => Record("unregister"))
            .Returns(Task.CompletedTask);
        _routingMock
            .Setup(r => r.RefreshEntryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _subscriptionMock
            .Setup(s => s.Subscribe(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<Func<QueuedMessageResponse, CancellationToken, Task>>()))
            .Callback<string, Guid, Func<QueuedMessageResponse, CancellationToken, Task>>((_, id, callback) =>
            {
                _subscriberConnectionId = id;
                _subscriberCallback = callback;
                Record("subscribe");
                _pump ??= Task.Run(PumpInbound);
                _subscribed.TrySetResult();
            });

        _subscriptionMock
            .Setup(s => s.Unsubscribe(It.IsAny<string>(), It.IsAny<Guid>()))
            .Callback<string, Guid>((_, _) =>
            {
                Record("unsubscribe");
                _subscriberCallback = null;
            });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _pumpCts.CancelAsync();

        if (_pump is not null)
        {
            try { await _pump; } catch (OperationCanceledException) { }
        }

        _pumpCts.Dispose();
        _inboundSemaphore.Dispose();
    }

    // ----------------------------------------------------------------
    // Helpers — inbound channel control
    // ----------------------------------------------------------------

    /// <summary>Delivers a message to the subscribed callback.</summary>
    private void PushInbound(QueuedMessageResponse message)
    {
        _inboundMessages.Enqueue(message);
        _inboundSemaphore.Release();
    }

    private async Task PumpInbound()
    {
        while (!_pumpCts.IsCancellationRequested)
        {
            try
            {
                await _inboundSemaphore.WaitAsync(_pumpCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!_inboundMessages.TryDequeue(out var message)) continue;

            var callback = _subscriberCallback;
            if (callback is null) continue;

            try
            {
                await callback(message, _pumpCts.Token);
            }
            catch (Exception ex)
            {
                _testOutputHelper.WriteLine($"Subscriber threw: {ex.Message}");
            }
        }
    }

    // ----------------------------------------------------------------
    // Helpers — publishes and events
    // ----------------------------------------------------------------

    private void Record(string evt)
    {
        lock (_gate) _events.Add(evt);
    }

    private int IndexOfEvent(string prefix)
    {
        lock (_gate) return _events.FindIndex(e => e.StartsWith(prefix, StringComparison.Ordinal));
    }

    private bool HasPublished(CommsMessageType type)
    {
        lock (_gate) return _published.Any(p => p.Payload.MessageType == type);
    }

    private QueuedMessageRequest? FindPublished(CommsMessageType type)
    {
        lock (_gate) return _published.LastOrDefault(p => p.Payload.MessageType == type);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }

        Assert.Fail($"Timed out waiting for {because}.");
    }

    // ----------------------------------------------------------------
    // Helpers — OCPP message builders
    // ----------------------------------------------------------------

    private static string CreateOcppCall(string messageId, string action, string payload = "{}")
        => $"[2,\"{messageId}\",\"{action}\",{payload}]";

    private static string CreateOcppCallResult(string messageId, string payload = "{}")
        => $"[3,\"{messageId}\",{payload}]";

    private static QueuedMessageResponse BuildDelivery(string clientId, string connectionId, string ocpp)
        => new()
        {
            ClientIdentifier = clientId,
            Payload = new Comms
            {
                MessageType = CommsMessageType.OcppFrame,
                ClientIdentifier = clientId,
                Payload = ByteString.CopyFrom(Encoding.UTF8.GetBytes(ocpp)),
                ConnectionIdentifier = connectionId,
            },
        };

    // ----------------------------------------------------------------
    // Helpers — WebSocket mocks
    // ----------------------------------------------------------------

    private static Mock<WebSocket> CreateClosingWebSocketMock()
    {
        var wsMock = new Mock<WebSocket>();
        wsMock.Setup(ws => ws.State).Returns(WebSocketState.Open);
        wsMock.Setup(ws => ws.ReceiveAsync(
                It.IsAny<ArraySegment<byte>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true,
                WebSocketCloseStatus.NormalClosure, "done"));
        wsMock.Setup(ws => ws.CloseStatus).Returns(WebSocketCloseStatus.NormalClosure);
        wsMock.Setup(ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return wsMock;
    }

    private static ConcurrentQueue<byte[]> WireWebSocketSendCapture(Mock<WebSocket> wsMock)
    {
        var sentToWs = new ConcurrentQueue<byte[]>();
        wsMock.Setup(ws => ws.SendAsync(
                It.IsAny<ArraySegment<byte>>(),
                WebSocketMessageType.Text,
                true,
                It.IsAny<CancellationToken>()))
            .Callback<ArraySegment<byte>, WebSocketMessageType, bool, CancellationToken>(
                (data, _, _, _) => sentToWs.Enqueue(data.ToArray()))
            .Returns(Task.CompletedTask);
        wsMock.Setup(ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return sentToWs;
    }

    private WebSocketDigestionService CreateService() =>
        new(_configMock.Object,
            _loggerMock.Object,
            _senderMock.Object,
            _subscriptionMock.Object,
            _routingMock.Object,
            _instanceMock.Object,
            _hostLifetimeMock.Object);

    private async Task<(OpenWebSocket Ws, Task Consume, ConcurrentQueue<byte[]> Sent)> StartConsumeAsync(
        WebSocketDigestionService service, string clientId = TEST_CLIENT_ID)
    {
        var ws = new OpenWebSocket();
        var sent = WireWebSocketSendCapture(ws.Mock);
        var consume = service.Consume(ws.Mock.Object, clientId);
        await _subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        return (ws, consume, sent);
    }

    // A websocket the test drives: Push() hands the service one complete message,
    // PushFragments() splits one message across frames, PushClose() ends the socket.
    private sealed class OpenWebSocket
    {
        private sealed record Inbound(byte[][] Fragments, bool Close);

        private readonly Channel<Inbound> _inbound = Channel.CreateUnbounded<Inbound>();
        private readonly ConcurrentQueue<(byte[] Data, WebSocketReceiveResult Result)> _frames = new();
        private volatile bool _closed;

        public Mock<WebSocket> Mock { get; }

        public OpenWebSocket()
        {
            Mock = new Mock<WebSocket>();
            Mock.Setup(ws => ws.State).Returns(WebSocketState.Open);
            Mock.Setup(ws => ws.CloseStatus).Returns(() => _closed ? WebSocketCloseStatus.NormalClosure : null);
            Mock.Setup(ws => ws.ReceiveAsync(
                    It.IsAny<ArraySegment<byte>>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (ArraySegment<byte> buffer, CancellationToken ct) =>
                {
                    if (!_frames.TryDequeue(out var frame))
                    {
                        var inbound = await _inbound.Reader.ReadAsync(ct);
                        if (inbound.Close)
                        {
                            _closed = true;
                            frame = (Array.Empty<byte>(), new WebSocketReceiveResult(0,
                                WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, "done"));
                        }
                        else
                        {
                            for (var i = 0; i < inbound.Fragments.Length; i++)
                            {
                                var part = inbound.Fragments[i];
                                _frames.Enqueue((part, new WebSocketReceiveResult(
                                    part.Length, WebSocketMessageType.Text, i == inbound.Fragments.Length - 1)));
                            }
                            _frames.TryDequeue(out frame);
                        }
                    }

                    if (frame.Result.CloseStatus.HasValue)
                    {
                        return frame.Result;
                    }

                    frame.Data.CopyTo(buffer.Array!, buffer.Offset);
                    return frame.Result;
                });
            Mock.Setup(ws => ws.CloseAsync(
                    It.IsAny<WebSocketCloseStatus>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
        }

        public void Push(byte[] data) => _inbound.Writer.TryWrite(new Inbound([data], false));

        public void PushFragments(params byte[][] fragments) =>
            _inbound.Writer.TryWrite(new Inbound(fragments, false));

        public void PushClose() => _inbound.Writer.TryWrite(new Inbound([], true));
    }

    // ================================================================
    // Constructor validation
    // ================================================================

    [Fact]
    public void ThrowOnNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new WebSocketDigestionService(null!, _loggerMock.Object, _senderMock.Object,
                _subscriptionMock.Object, _routingMock.Object, _instanceMock.Object,
                _hostLifetimeMock.Object));
    }

    [Fact]
    public void ThrowOnNullLogger()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new WebSocketDigestionService(_configMock.Object, null!, _senderMock.Object,
                _subscriptionMock.Object, _routingMock.Object, _instanceMock.Object,
                _hostLifetimeMock.Object));
    }

    [Fact]
    public void ThrowOnNullSender()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new WebSocketDigestionService(_configMock.Object, _loggerMock.Object, null!,
                _subscriptionMock.Object, _routingMock.Object, _instanceMock.Object,
                _hostLifetimeMock.Object));
    }

    [Fact]
    public void ThrowOnNullSubscriptionReceiver()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new WebSocketDigestionService(_configMock.Object, _loggerMock.Object, _senderMock.Object,
                null!, _routingMock.Object, _instanceMock.Object,
                _hostLifetimeMock.Object));
    }

    [Fact]
    public void ThrowOnNullRoutingTable()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new WebSocketDigestionService(_configMock.Object, _loggerMock.Object, _senderMock.Object,
                _subscriptionMock.Object, null!, _instanceMock.Object,
                _hostLifetimeMock.Object));
    }

    [Fact]
    public void ThrowOnNullInstanceIdentifier()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new WebSocketDigestionService(_configMock.Object, _loggerMock.Object, _senderMock.Object,
                _subscriptionMock.Object, _routingMock.Object, null!,
                _hostLifetimeMock.Object));
    }

    [Fact]
    public void ThrowOnNullHostLifetime()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new WebSocketDigestionService(_configMock.Object, _loggerMock.Object, _senderMock.Object,
                _subscriptionMock.Object, _routingMock.Object, _instanceMock.Object,
                null!));
    }

    // ================================================================
    // Consume argument & config validation
    // ================================================================

    [Fact]
    public async Task ThrowOnNullWebSocket()
    {
        await using var service = CreateService();
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => service.Consume(null!, TEST_CLIENT_ID));
    }

    [Fact]
    public async Task ThrowOnNullClientIdentifier()
    {
        var wsMock = new Mock<WebSocket>();
        await using var service = CreateService();
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => service.Consume(wsMock.Object, null!));
    }

    [Fact]
    public async Task ThrowWhenConsumedAfterDispose()
    {
        var wsMock = new Mock<WebSocket>();
        var service = CreateService();
        await service.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => service.Consume(wsMock.Object, TEST_CLIENT_ID));
    }

    [Fact]
    public async Task ThrowWhenRequestQueueNotConfigured()
    {
        _commsSectionMock.Setup(s => s["RequestQueue"]).Returns((string?)null);
        var wsMock = new Mock<WebSocket>();
        await using var service = CreateService();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.Consume(wsMock.Object, TEST_CLIENT_ID));
    }

    // ================================================================
    // Lifecycle
    // ================================================================

    [Fact]
    public async Task DisposeIdempotently()
    {
        var service = CreateService();
        await service.DisposeAsync();
        await service.DisposeAsync();
    }

    [Fact]
    public async Task CloseWebSocketOnDispose()
    {
        var wsMock = CreateClosingWebSocketMock();
        await using var service = CreateService();
        await service.Consume(wsMock.Object, TEST_CLIENT_ID);
        await service.DisposeAsync();

        wsMock.Verify(ws => ws.CloseAsync(
            WebSocketCloseStatus.NormalClosure,
            "Service disposing",
            CancellationToken.None), Times.AtLeastOnce);
    }

    // Consume must claim the charger on the routing table and subscribe to this
    // instance's response queue; disposal must give both back.
    [Fact]
    public async Task RegisterAndSubscribeOnConsumeThenReleaseOnDispose()
    {
        var wsMock = CreateClosingWebSocketMock();
        var service = CreateService();

        await service.Consume(wsMock.Object, TEST_CLIENT_ID);

        _routingMock.Verify(
            r => r.RegisterAsync(TEST_CLIENT_ID, It.IsAny<Guid>(), TEST_RESPONSE_QUEUE, It.IsAny<CancellationToken>()),
            Times.Once);
        _subscriptionMock.Verify(
            s => s.Subscribe(TEST_CLIENT_ID, It.IsAny<Guid>(), It.IsAny<Func<QueuedMessageResponse, CancellationToken, Task>>()),
            Times.Once);

        await service.DisposeAsync();

        _subscriptionMock.Verify(s => s.Unsubscribe(TEST_CLIENT_ID, It.IsAny<Guid>()), Times.AtLeastOnce);
        _routingMock.Verify(
            r => r.UnregisterAsync(TEST_CLIENT_ID, It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Teardown must release exactly what this socket registered, so a successor's
    // routing entry and subscription for the same charger are left alone.
    [Fact]
    public async Task ReleaseRoutingWithTheSameConnectionIdItRegistered()
    {
        var service = CreateService();
        await service.Consume(CreateClosingWebSocketMock().Object, TEST_CLIENT_ID);
        await service.DisposeAsync();

        Assert.NotEqual(Guid.Empty, _connectionId);
        Assert.Equal(_connectionId, _subscriberConnectionId);
        _routingMock.Verify(r => r.UnregisterAsync(TEST_CLIENT_ID, _connectionId, It.IsAny<CancellationToken>()), Times.Once);
        _subscriptionMock.Verify(s => s.Unsubscribe(TEST_CLIENT_ID, _connectionId), Times.AtLeastOnce);
    }

    // Two sockets for the same charger must never share an id.
    [Fact]
    public async Task UseADistinctConnectionIdPerSocket()
    {
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var service = CreateService();
            await service.Consume(CreateClosingWebSocketMock().Object, TEST_CLIENT_ID);
            await service.DisposeAsync();
        }

        Assert.Equal(2, _registeredIds.Distinct().Count());
    }

    // A charger that never connected must not touch the routing table.
    [Fact]
    public async Task NotUnregisterWhenNeverConsumed()
    {
        var service = CreateService();
        await service.DisposeAsync();

        _routingMock.Verify(
            r => r.UnregisterAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _subscriptionMock.Verify(s => s.Unsubscribe(It.IsAny<string>(), It.IsAny<Guid>()), Times.Never);
        Assert.False(HasPublished(CommsMessageType.ClientDisconnect));
    }

    // A failing routing unregister must not prevent the socket from closing down.
    [Fact]
    public async Task SurviveRoutingUnregisterFailureOnDispose()
    {
        _routingMock
            .Setup(r => r.UnregisterAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis is down"));

        var wsMock = CreateClosingWebSocketMock();
        var service = CreateService();
        await service.Consume(wsMock.Object, TEST_CLIENT_ID);

        await service.DisposeAsync();

        wsMock.Verify(ws => ws.CloseAsync(
            WebSocketCloseStatus.NormalClosure,
            "Service disposing",
            CancellationToken.None), Times.AtLeastOnce);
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

        await using var service = CreateService();
        await service.Consume(wsMock.Object, TEST_CLIENT_ID);

        Assert.False(HasPublished(CommsMessageType.OcppFrame));
    }

    // ================================================================
    // Connection events
    // ================================================================

    // Core learns the charger exists only after its route is in place.
    [Fact]
    public async Task PublishClientConnectAfterRegister()
    {
        var service = CreateService();
        await service.Consume(CreateClosingWebSocketMock().Object, TEST_CLIENT_ID);

        var register = IndexOfEvent("register:");
        var connect = IndexOfEvent("send:ClientConnect");
        Assert.True(register >= 0, "route was never registered");
        Assert.True(connect >= 0, "ClientConnect was never published");
        Assert.True(register < connect, "ClientConnect was published before the route was registered");
    }

    [Fact]
    public async Task ClientConnectCarriesConnectionId()
    {
        var service = CreateService();
        await service.Consume(CreateClosingWebSocketMock().Object, TEST_CLIENT_ID);

        var connect = FindPublished(CommsMessageType.ClientConnect);
        Assert.NotNull(connect);
        Assert.Equal(TEST_CLIENT_ID, connect!.ClientIdentifier);
        Assert.Equal(TEST_RESPONSE_QUEUE, connect.ResponseQueue);
        Assert.Equal(TEST_CLIENT_ID, connect.Payload.ClientIdentifier);
        Assert.Equal(_connectionId.ToString(), connect.Payload.ConnectionIdentifier);
        Assert.Empty(connect.Payload.Payload);
    }

    // Core must see the route gone before it decides whether to un-boot the charger.
    [Fact]
    public async Task PublishClientDisconnectAfterUnregister()
    {
        var service = CreateService();
        await service.Consume(CreateClosingWebSocketMock().Object, TEST_CLIENT_ID);
        await service.DisposeAsync();

        var unregister = IndexOfEvent("unregister");
        var disconnect = IndexOfEvent("send:ClientDisconnect");
        Assert.True(unregister >= 0, "route was never unregistered");
        Assert.True(disconnect >= 0, "ClientDisconnect was never published");
        Assert.True(unregister < disconnect, "ClientDisconnect was published before the route was unregistered");
    }

    [Fact]
    public async Task ClientDisconnectCarriesConnectionId()
    {
        var service = CreateService();
        await service.Consume(CreateClosingWebSocketMock().Object, TEST_CLIENT_ID);
        await service.DisposeAsync();

        var disconnect = FindPublished(CommsMessageType.ClientDisconnect);
        Assert.NotNull(disconnect);
        Assert.Equal(TEST_CLIENT_ID, disconnect!.ClientIdentifier);
        Assert.Equal(TEST_RESPONSE_QUEUE, disconnect.ResponseQueue);
        Assert.Equal(_connectionId.ToString(), disconnect.Payload.ConnectionIdentifier);
        Assert.Empty(disconnect.Payload.Payload);
    }

    // ================================================================
    // Ingress
    // ================================================================

    // WebApi is a bridge: every complete message goes to Core unchanged, wrapped
    // as one OcppFrame tagged with this socket's connection id.
    [Fact]
    public async Task PublishOcppFrameForIncomingMessage()
    {
        await using var service = CreateService();
        var (ws, consume, _) = await StartConsumeAsync(service);

        var raw = Encoding.UTF8.GetBytes(CreateOcppCall("req-1", "BootNotification"));
        ws.Push(raw);

        await WaitUntilAsync(() => HasPublished(CommsMessageType.OcppFrame), "frame published");

        var frame = FindPublished(CommsMessageType.OcppFrame)!;
        Assert.Equal(TEST_CLIENT_ID, frame.ClientIdentifier);
        Assert.Equal(TEST_RESPONSE_QUEUE, frame.ResponseQueue);
        Assert.Equal(TEST_CLIENT_ID, frame.Payload.ClientIdentifier);
        Assert.Equal(_connectionId.ToString(), frame.Payload.ConnectionIdentifier);
        Assert.Equal(raw, frame.Payload.Payload.ToByteArray());

        ws.PushClose();
        await consume;
    }

    // WebApi never parses OCPP, so garbage is forwarded untouched rather than dropped.
    [Fact]
    public async Task ForwardUnparseableMessageAsOcppFrame()
    {
        await using var service = CreateService();
        var (ws, consume, _) = await StartConsumeAsync(service);

        var raw = Encoding.UTF8.GetBytes("not-a-valid-ocpp-message");
        ws.Push(raw);

        await WaitUntilAsync(() => HasPublished(CommsMessageType.OcppFrame), "frame published");

        var frame = FindPublished(CommsMessageType.OcppFrame)!;
        Assert.Equal(raw, frame.Payload.Payload.ToByteArray());

        ws.PushClose();
        await consume;
    }

    [Fact]
    public async Task PublishEachCompleteMessage()
    {
        await using var service = CreateService();
        var (ws, consume, _) = await StartConsumeAsync(service);

        var first = Encoding.UTF8.GetBytes(CreateOcppCall("req-1", "BootNotification"));
        var second = Encoding.UTF8.GetBytes(CreateOcppCallResult("out-1"));
        ws.Push(first);
        ws.Push(second);

        await WaitUntilAsync(() =>
        {
            lock (_gate)
            {
                return _published.Count(p => p.Payload.MessageType == CommsMessageType.OcppFrame) == 2;
            }
        }, "both frames published");

        var frames = new List<QueuedMessageRequest>();
        lock (_gate)
        {
            frames.AddRange(_published.Where(p => p.Payload.MessageType == CommsMessageType.OcppFrame));
        }

        Assert.Equal(first, frames[0].Payload.Payload.ToByteArray());
        Assert.Equal(second, frames[1].Payload.Payload.ToByteArray());

        ws.PushClose();
        await consume;
    }

    // A single OCPP message may arrive split across several websocket frames.
    [Fact]
    public async Task AssembleFragmentsIntoOneFrame()
    {
        await using var service = CreateService();
        var (ws, consume, _) = await StartConsumeAsync(service);

        var raw = Encoding.UTF8.GetBytes(CreateOcppCall("req-1", "BootNotification"));
        ws.PushFragments(raw[..10], raw[10..25], raw[25..]);

        await WaitUntilAsync(() => HasPublished(CommsMessageType.OcppFrame), "fragment published");

        var frame = FindPublished(CommsMessageType.OcppFrame)!;
        Assert.Equal(raw, frame.Payload.Payload.ToByteArray());

        ws.PushClose();
        await consume;
    }

    // ================================================================
    // Delivery
    // ================================================================

    // A delivery addressed to this socket is written to it as the raw payload.
    [Fact]
    public async Task WriteDeliveryToSocketWhenConnectionMatches()
    {
        await using var service = CreateService();
        var (ws, consume, sent) = await StartConsumeAsync(service);

        var ocpp = CreateOcppCallResult("req-1");
        PushInbound(BuildDelivery(TEST_CLIENT_ID, _connectionId.ToString(), ocpp));

        await WaitUntilAsync(() => sent.Count == 1, "delivery written");

        Assert.Equal(ocpp, Encoding.UTF8.GetString(Assert.Single(sent)));

        ws.PushClose();
        await consume;
    }

    // Deliveries for another connection of the same charger must never reach this
    // socket, or a reconnected charger would talk over its successor.
    [Fact]
    public async Task DropDeliveryWhenConnectionDoesNotMatch()
    {
        await using var service = CreateService();
        var (ws, consume, sent) = await StartConsumeAsync(service);

        PushInbound(BuildDelivery(TEST_CLIENT_ID, Guid.NewGuid().ToString(), CreateOcppCallResult("stale")));
        PushInbound(BuildDelivery(TEST_CLIENT_ID, _connectionId.ToString(), CreateOcppCallResult("live")));

        await WaitUntilAsync(() => sent.Count >= 1, "live delivery written");
        await Task.Delay(50);

        Assert.Single(sent);
        Assert.Equal(CreateOcppCallResult("live"), Encoding.UTF8.GetString(sent.Single()));

        ws.PushClose();
        await consume;
    }

    [Fact]
    public async Task WriteEveryMatchingDelivery()
    {
        await using var service = CreateService();
        var (ws, consume, sent) = await StartConsumeAsync(service);

        var first = CreateOcppCallResult("out-1");
        var second = CreateOcppCallResult("out-2");
        PushInbound(BuildDelivery(TEST_CLIENT_ID, _connectionId.ToString(), first));
        PushInbound(BuildDelivery(TEST_CLIENT_ID, _connectionId.ToString(), second));

        await WaitUntilAsync(() => sent.Count == 2, "both deliveries written");

        Assert.Equal(first, Encoding.UTF8.GetString(sent.ElementAt(0)));
        Assert.Equal(second, Encoding.UTF8.GetString(sent.ElementAt(1)));

        ws.PushClose();
        await consume;
    }
}
