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
    private const string INGRESS_CHANNEL = "test-ingress-channel";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";
    private const string PROTOCOL = "ocpp2.0.1";
    private const long CONNECTED_AT = 1730000000123L;
    private static readonly ChargerSession Session = new(
        CLIENT_ID,
        "b2b0e0c6-4c62-4f0c-9a6d-4f5d9f2f9a11",
        PROTOCOL,
        CONNECTED_AT);

    private readonly Mock<IMessagePublisher> _publisherMock = new();
    private readonly Mock<IInstanceIdentifier> _instanceMock = new();
    private readonly List<(string Channel, byte[] Payload)> _published = [];

    public RedisChargerIngressShould()
    {
        _instanceMock.Setup(i => i.RoutingKey).Returns(ROUTING_KEY);
        _publisherMock
            .Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], CancellationToken>((channel, payload, _) =>
                _published.Add((channel, payload)))
            .Returns(Task.CompletedTask);
    }

    private RedisChargerIngress CreateIngress() =>
        new(_publisherMock.Object,
            _instanceMock.Object,
            new RedisTransportOptions { IngressChannel = INGRESS_CHANNEL },
            NullLogger<RedisChargerIngress>.Instance);

    private void AssertEnvelope(CommsMessageType expectedType, byte[] expectedPayload)
    {
        var (channel, raw) = Assert.Single(_published);
        Assert.Equal(INGRESS_CHANNEL, channel);

        var envelope = QueuedMessageRequest.Parser.ParseFrom(raw);
        Assert.Equal(CLIENT_ID, envelope.ClientIdentifier);
        Assert.Equal(ROUTING_KEY, envelope.RoutingKey);
        Assert.Equal(CLIENT_ID, envelope.Payload.ClientIdentifier);
        Assert.Equal(expectedType, envelope.Payload.MessageType);
        Assert.Equal(Session.ConnectionId, envelope.Payload.ConnectionIdentifier);
        Assert.Equal(CONNECTED_AT, envelope.Payload.ConnectedAtUnixMs);
        Assert.Equal(PROTOCOL, envelope.Payload.Protocol);
        Assert.Equal(expectedPayload, envelope.Payload.Payload.ToByteArray());
    }

    [Fact]
    public async Task PublishClientConnectWithEmptyPayload()
    {
        await CreateIngress().ConnectAsync(Session);

        AssertEnvelope(CommsMessageType.ClientConnect, []);
    }

    [Fact]
    public async Task PublishOcppFrameWithTheSameBytes()
    {
        var frame = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");

        await CreateIngress().FrameAsync(Session, frame);

        AssertEnvelope(CommsMessageType.OcppFrame, frame);
    }

    [Fact]
    public async Task PublishClientDisconnectWithEmptyPayload()
    {
        await CreateIngress().DisconnectAsync(Session);

        AssertEnvelope(CommsMessageType.ClientDisconnect, []);
    }
}
