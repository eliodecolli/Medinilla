using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.RealTime;
using Medinilla.Transport.Redis.Gateway;
using Medinilla.Transport.Redis.Comms;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text;
using CommsMessage = Medinilla.Transport.Redis.Comms.Comms;

namespace Medinilla.Transport.Redis.Tests.Gateway;

public class RedisChargerIngressShould
{
    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string WORK_QUEUE = "test-work-queue";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";
    private const string PROTOCOL = "ocpp2.0.1";
    private static readonly ChargerSession Session = new(
        CLIENT_ID,
        "b2b0e0c6-4c62-4f0c-9a6d-4f5d9f2f9a11",
        PROTOCOL);
    private static readonly ChargerRoute Route = new(ROUTING_KEY, Session.ConnectionId, PROTOCOL);

    private readonly Mock<IMessagePublisher> _publisherMock = new();
    private readonly Mock<IInstanceIdentifier> _instanceMock = new();
    private readonly Mock<IChargerRouteTable> _routeTableMock = new();
    private readonly List<(string Channel, byte[] Payload)> _published = [];
    private readonly List<string> _events = [];

    public RedisChargerIngressShould()
    {
        _instanceMock.Setup(i => i.RoutingKey).Returns(ROUTING_KEY);
        _publisherMock
            .Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], CancellationToken>((channel, payload, _) =>
            {
                _events.Add("publish");
                _published.Add((channel, payload));
            })
            .Returns(Task.CompletedTask);
        _routeTableMock
            .Setup(t => t.RegisterAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()))
            .Callback<string, ChargerRoute, CancellationToken>((_, _, _) => _events.Add("register"))
            .Returns(Task.CompletedTask);
        _routeTableMock
            .Setup(t => t.UnregisterAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()))
            .Callback<string, ChargerRoute, CancellationToken>((_, _, _) => _events.Add("unregister"))
            .Returns(Task.CompletedTask);
    }

    private RedisChargerIngress CreateIngress() =>
        new(_publisherMock.Object,
            _instanceMock.Object,
            _routeTableMock.Object,
            new GatewayRouteKeeper(
                _routeTableMock.Object,
                TimeProvider.System,
                NullLogger<GatewayRouteKeeper>.Instance),
            new RedisTransportOptions { WorkQueue = WORK_QUEUE },
            NullLogger<RedisChargerIngress>.Instance);

    private void AssertEnvelope(CommsMessageType expectedType, byte[] expectedPayload)
    {
        var (channel, raw) = Assert.Single(_published);
        Assert.Equal(WORK_QUEUE, channel);

        var envelope = QueuedMessageRequest.Parser.ParseFrom(raw);
        Assert.Equal(CLIENT_ID, envelope.ClientIdentifier);
        Assert.Equal(ROUTING_KEY, envelope.RoutingKey);
        Assert.Equal(CLIENT_ID, envelope.Payload.ClientIdentifier);
        Assert.Equal(expectedType, envelope.Payload.MessageType);
        Assert.Equal(Session.ConnectionId, envelope.Payload.ConnectionIdentifier);
        Assert.Equal(PROTOCOL, envelope.Payload.Protocol);
        Assert.Equal(expectedPayload, envelope.Payload.Payload.ToByteArray());
    }

    [Fact]
    public async Task ConnectRegistersTheRouteAndPublishesNothing()
    {
        await CreateIngress().ConnectAsync(Session);

        _routeTableMock.Verify(
            t => t.RegisterAsync(CLIENT_ID, Route, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Empty(_published);
        Assert.Equal(["register"], _events);
    }

    [Fact]
    public async Task PublishOcppFrameWithTheSameBytes()
    {
        var frame = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");

        await CreateIngress().FrameAsync(Session, frame);

        AssertEnvelope(CommsMessageType.OcppFrame, frame);
    }

    [Fact]
    public async Task PublishClientDisconnectEvenWhenUnregisterFails()
    {
        _routeTableMock
            .Setup(t => t.UnregisterAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));

        await CreateIngress().DisconnectAsync(Session);

        AssertEnvelope(CommsMessageType.ClientDisconnect, []);
    }

    [Fact]
    public async Task DisconnectUnregistersBeforePublishingClientDisconnect()
    {
        await CreateIngress().DisconnectAsync(Session);

        AssertEnvelope(CommsMessageType.ClientDisconnect, []);
        _routeTableMock.Verify(
            t => t.UnregisterAsync(CLIENT_ID, Route, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(["unregister", "publish"], _events);
    }
}
