using Medinilla.Core.Abstractions;
using Google.Protobuf;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Service.Communication;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using System.Collections.Concurrent;
using System.Text;

namespace Medinilla.Core.Service.Tests;

public class CoreInterfaceCommunicationShould : IDisposable
{
    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string CONNECTION_ID = "b2b0e0c6-4c62-4f0c-9a6d-4f5d9f2f9a11";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";
    private const long CONNECTED_AT = 1730000000123L;

    private readonly Mock<ICoreMessageSource> _messageSourceMock = new();
    private readonly Mock<ILogger<CoreInterfaceCommunication>> _loggerMock = new();
    private readonly Mock<IOcppCallRouter> _routerMock = new();

    private readonly ServiceProvider _serviceProvider;

    // Feeds ReceiveAsync one item at a time, blocking in between like BLPOP.
    private readonly ConcurrentQueue<CoreMessage?> _messages = new();
    private readonly SemaphoreSlim _available = new(0);

    public CoreInterfaceCommunicationShould()
    {
        var services = new ServiceCollection();
        services.AddKeyedScoped<IOcppCallRouter>(OcppProtocols.Ocpp201, (_, _) => _routerMock.Object);
        _serviceProvider = services.BuildServiceProvider();

        _messageSourceMock
            .Setup(s => s.ReceiveAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(async ct =>
            {
                await _available.WaitAsync(ct);
                _messages.TryDequeue(out var message);
                return message;
            });
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        _available.Dispose();
        GC.SuppressFinalize(this);
    }

    private CoreInterfaceCommunication CreateService()
        => new(_serviceProvider, _messageSourceMock.Object, _loggerMock.Object);

    private void Push(CoreMessage? message)
    {
        _messages.Enqueue(message);
        _available.Release();
    }

    private void PushRequest(
        CommsMessageType type,
        byte[] payload,
        string connectionId = CONNECTION_ID,
        string routingKey = ROUTING_KEY,
        long connectedAtUnixMs = CONNECTED_AT)
        => Push(new IngressMessage(new QueuedMessageRequest
        {
            ClientIdentifier = CLIENT_ID,
            RoutingKey = routingKey,
            Payload = new Comms
            {
                MessageType = type,
                ClientIdentifier = CLIENT_ID,
                ConnectionIdentifier = connectionId,
                ConnectedAtUnixMs = connectedAtUnixMs,
                Payload = ByteString.CopyFrom(payload),
            },
        }.ToByteArray()));

    private void PushReady(string chargerId)
        => Push(new ChargerReadyMessage(chargerId));

    private sealed record UnknownMessage : CoreMessage;

    private static async Task<bool> Settles(Task task, int timeoutMs = 2000)
        => await Task.WhenAny(task, Task.Delay(timeoutMs)) == task;

    /// <summary>Runs the loop until <paramref name="signal"/> fires, then tears it down.</summary>
    private async Task<bool> RunUntil(Task signal, Action pump)
    {
        using var cts = new CancellationTokenSource();
        var service = CreateService();
        var loop = service.Run(cts.Token);

        pump();

        var settled = await Settles(signal);

        await cts.CancelAsync();
        _available.Release();
        await Settles(loop);

        return settled;
    }

    [Fact]
    public async Task DispatchOcppFramesToTheRouter()
    {
        const string customRoutingKey = "medinilla.ws.cafebabe.response";
        var ocpp = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");

        var handled = new TaskCompletionSource<IngressFrame>();
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Callback<IngressFrame, CancellationToken>((frame, _) => handled.TrySetResult(frame))
            .Returns(Task.CompletedTask);

        Assert.True(await RunUntil(handled.Task, () =>
            PushRequest(CommsMessageType.OcppFrame, ocpp, CONNECTION_ID, customRoutingKey)));

        var frame = await handled.Task;
        Assert.Equal(CLIENT_ID, frame.ChargerId);
        Assert.Equal(CONNECTION_ID, frame.ConnectionId);
        Assert.Equal(customRoutingKey, frame.RoutingKey);
        Assert.Equal(CONNECTED_AT, frame.ConnectedAtUnixMs);
        Assert.Equal(ocpp, frame.Payload);
    }

    [Fact]
    public async Task DispatchClientConnectToTheRouter()
    {
        var connected = new TaskCompletionSource<(string ChargerId, ChargerConnection Connection)>();
        _routerMock
            .Setup(r => r.HandleConnectAsync(It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<CancellationToken>()))
            .Callback<string, ChargerConnection, CancellationToken>((charger, connection, _) =>
                connected.TrySetResult((charger, connection)))
            .Returns(Task.CompletedTask);

        Assert.True(await RunUntil(connected.Task, () =>
            PushRequest(CommsMessageType.ClientConnect, [])));

        var (chargerId, connection) = await connected.Task;
        Assert.Equal(CLIENT_ID, chargerId);
        Assert.Equal(new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT), connection);
    }

    [Fact]
    public async Task DispatchClientDisconnectToTheRouter()
    {
        var disconnected = new TaskCompletionSource<(string ChargerId, string ConnectionId)>();
        _routerMock
            .Setup(r => r.HandleDisconnectAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((charger, connection, _) =>
                disconnected.TrySetResult((charger, connection)))
            .Returns(Task.CompletedTask);

        Assert.True(await RunUntil(disconnected.Task, () =>
            PushRequest(CommsMessageType.ClientDisconnect, [])));

        var (chargerId, connectionId) = await disconnected.Task;
        Assert.Equal(CLIENT_ID, chargerId);
        Assert.Equal(CONNECTION_ID, connectionId);
    }

    [Fact]
    public async Task DispatchReadyChargerIdsToTheRouter()
    {
        const string readyCharger = "charger-from-ready-list";

        var dispatched = new TaskCompletionSource<string>();
        _routerMock
            .Setup(r => r.DispatchReadyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((charger, _) => dispatched.TrySetResult(charger))
            .Returns(Task.CompletedTask);

        Assert.True(await RunUntil(dispatched.Task, () => PushReady(readyCharger)));

        Assert.Equal(readyCharger, await dispatched.Task);
    }

    [Fact]
    public async Task DropLegacyFrameTypesAndKeepRunning()
    {
        var handled = new TaskCompletionSource();
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Callback(() => handled.TrySetResult())
            .Returns(Task.CompletedTask);

        var settled = await RunUntil(handled.Task, () =>
        {
            PushRequest(CommsMessageType.OcppRequest, Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]"));
            PushRequest(CommsMessageType.OcppResponse, Encoding.UTF8.GetBytes("[3,\"req-1\",{}]"));
            PushRequest(CommsMessageType.OcppFrame, Encoding.UTF8.GetBytes("[2,\"req-2\",\"BootNotification\",{}]"));
        });

        Assert.True(settled, "loop stopped after a legacy frame type");
        _routerMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DropMalformedEnvelopesAndKeepRunning()
    {
        var handled = new TaskCompletionSource();
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Callback(() => handled.TrySetResult())
            .Returns(Task.CompletedTask);

        var settled = await RunUntil(handled.Task, () =>
        {
            Push(new IngressMessage([0xFF, 0xFF, 0xFF, 0xFF]));
            PushRequest(CommsMessageType.OcppFrame, Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]"));
        });

        Assert.True(settled, "loop stopped after a malformed envelope");
    }

    [Fact]
    public async Task DropUnknownCoreMessagesAndKeepRunning()
    {
        var handled = new TaskCompletionSource();
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Callback(() => handled.TrySetResult())
            .Returns(Task.CompletedTask);

        var settled = await RunUntil(handled.Task, () =>
        {
            Push(new UnknownMessage());
            PushRequest(CommsMessageType.OcppFrame, Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]"));
        });

        Assert.True(settled, "loop stopped after an unknown core message");
        _routerMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
