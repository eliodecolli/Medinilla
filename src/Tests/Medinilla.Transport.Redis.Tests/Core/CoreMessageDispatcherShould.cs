using Medinilla.Core.Abstractions;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using System.Text;

namespace Medinilla.Transport.Redis.Tests.Core;

public class CoreMessageDispatcherShould : IDisposable
{
    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string CONNECTION_ID = "b2b0e0c6-4c62-4f0c-9a6d-4f5d9f2f9a11";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";

    private readonly Mock<ICoreMessageSource> _messageSourceMock = new();
    private readonly Mock<ILogger<CoreMessageDispatcher>> _loggerMock = new();
    private readonly Mock<ILogger<RedisWorkQueueWorker>> _workerLoggerMock = new();
    private readonly Mock<IOcppCallRouter> _routerMock = new();

    private readonly ServiceProvider _serviceProvider;

    public CoreMessageDispatcherShould()
    {
        var services = new ServiceCollection();
        services.AddKeyedScoped<IOcppCallRouter>(OcppProtocols.Ocpp201, (_, _) => _routerMock.Object);
        _serviceProvider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        GC.SuppressFinalize(this);
    }

    private CoreMessageDispatcher CreateDispatcher()
        => new(_serviceProvider, _loggerMock.Object);

    private static WorkQueueMessage Work(
        CommsMessageType type,
        byte[] payload,
        string connectionId = CONNECTION_ID,
        string routingKey = ROUTING_KEY,
        string protocol = OcppProtocols.Ocpp201)
        => new(new QueuedMessageRequest
        {
            ClientIdentifier = CLIENT_ID,
            RoutingKey = routingKey,
            Payload = new Medinilla.Transport.Redis.Comms.Comms
            {
                MessageType = type,
                ClientIdentifier = CLIENT_ID,
                ConnectionIdentifier = connectionId,
                Payload = ByteString.CopyFrom(payload),
                Protocol = protocol,
            },
        }.ToByteArray());

    private sealed record UnknownMessage : CoreMessage;

    [Fact]
    public async Task DispatchOcppFramesToTheRouter()
    {
        const string customRoutingKey = "medinilla.ws.cafebabe.response";
        var ocpp = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");

        IngressFrame? handled = null;
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Callback<IngressFrame, CancellationToken>((frame, _) => handled = frame)
            .Returns(Task.CompletedTask);

        await CreateDispatcher().DispatchAsync(
            Work(CommsMessageType.OcppFrame, ocpp, CONNECTION_ID, customRoutingKey));

        Assert.NotNull(handled);
        Assert.Equal(CLIENT_ID, handled!.ChargerId);
        Assert.Equal(CONNECTION_ID, handled.ConnectionId);
        Assert.Equal(customRoutingKey, handled.RoutingKey);
        Assert.Equal(ocpp, handled.Payload);
    }

    [Fact]
    public async Task IgnoreClientConnect()
    {
        await CreateDispatcher().DispatchAsync(
            Work(CommsMessageType.ClientConnect, []));

        _routerMock.VerifyNoOtherCalls();
        _loggerMock.Verify(l => l.Log(
            LogLevel.Debug,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task DispatchClientDisconnectToTheRouter()
    {
        (string ChargerId, string ConnectionId)? disconnected = null;
        _routerMock
            .Setup(r => r.HandleDisconnectAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((charger, connection, _) =>
                disconnected = (charger, connection))
            .Returns(Task.CompletedTask);

        await CreateDispatcher().DispatchAsync(
            Work(CommsMessageType.ClientDisconnect, []));

        Assert.NotNull(disconnected);
        Assert.Equal(CLIENT_ID, disconnected!.Value.ChargerId);
        Assert.Equal(CONNECTION_ID, disconnected.Value.ConnectionId);
    }

    [Fact]
    public async Task ResolveTheRouterKeyedByTheEnvelopeProtocol()
    {
        var otherRouterMock = new Mock<IOcppCallRouter>();
        var services = new ServiceCollection();
        services.AddKeyedScoped<IOcppCallRouter>(OcppProtocols.Ocpp201, (_, _) => _routerMock.Object);
        services.AddKeyedScoped<IOcppCallRouter>(OcppProtocols.Ocpp16, (_, _) => otherRouterMock.Object);
        using var provider = services.BuildServiceProvider();
        var dispatcher = new CoreMessageDispatcher(provider, _loggerMock.Object);

        await dispatcher.DispatchAsync(Work(
            CommsMessageType.OcppFrame,
            Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]"),
            protocol: OcppProtocols.Ocpp16));

        otherRouterMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Once);
        _routerMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("")]
    [InlineData(OcppProtocols.Ocpp16)]
    public async Task DropEnvelopesWithEmptyOrUnregisteredProtocol(string protocol)
    {
        await CreateDispatcher().DispatchAsync(Work(
            CommsMessageType.OcppFrame,
            Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]"),
            protocol: protocol));

        _routerMock.VerifyNoOtherCalls();
        _loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task DropLegacyFrameTypesAndKeepRunning()
    {
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var dispatcher = CreateDispatcher();
        await dispatcher.DispatchAsync(
            Work(CommsMessageType.OcppRequest, Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]")));
        await dispatcher.DispatchAsync(
            Work(CommsMessageType.OcppResponse, Encoding.UTF8.GetBytes("[3,\"req-1\",{}]")));
        await dispatcher.DispatchAsync(
            Work(CommsMessageType.OcppFrame, Encoding.UTF8.GetBytes("[2,\"req-2\",\"BootNotification\",{}]")));

        _routerMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DropMalformedEnvelopesAndKeepRunning()
    {
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var dispatcher = CreateDispatcher();
        await dispatcher.DispatchAsync(new WorkQueueMessage([0xFF, 0xFF, 0xFF, 0xFF]));
        await dispatcher.DispatchAsync(
            Work(CommsMessageType.OcppFrame, Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]")));

        _routerMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DropUnknownCoreMessagesAndKeepRunning()
    {
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var dispatcher = CreateDispatcher();
        await dispatcher.DispatchAsync(new UnknownMessage());
        await dispatcher.DispatchAsync(
            Work(CommsMessageType.OcppFrame, Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]")));

        _routerMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WorkerDispatchesReceivedMessagesUntilStopped()
    {
        var frame = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");
        var message = Work(CommsMessageType.OcppFrame, frame);

        var handled = new TaskCompletionSource<IngressFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Callback<IngressFrame, CancellationToken>((f, _) => handled.TrySetResult(f))
            .Returns(Task.CompletedTask);

        var calls = 0;
        _messageSourceMock
            .Setup(s => s.ReceiveAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(async ct =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    return message;
                }

                await Task.Delay(Timeout.Infinite, ct);
                return null;
            });

        var worker = new RedisWorkQueueWorker(
            _messageSourceMock.Object,
            CreateDispatcher(),
            _workerLoggerMock.Object);

        await worker.StartAsync(CancellationToken.None);
        var dispatched = await handled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(CLIENT_ID, dispatched.ChargerId);
        Assert.Equal(frame, dispatched.Payload);
    }
}
