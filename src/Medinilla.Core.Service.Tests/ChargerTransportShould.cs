using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Communication;
using Medinilla.Core.SharedContracts.Comms;
using Medinilla.RealTime;
using Moq;
using System.Text;

namespace Medinilla.Core.Service.Tests;

public class ChargerTransportShould
{
    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";
    private const long CONNECTED_AT = 1730000000123L;
    private static readonly Guid ConnectionId = Guid.Parse("b2b0e0c6-4c62-4f0c-9a6d-4f5d9f2f9a11");
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("[2,\"out-1\",\"Reset\",{}]");

    private readonly Mock<IMessagePublisher> _publisherMock = new();

    private ChargerTransport CreateTransport()
        => new(_publisherMock.Object);

    [Fact]
    public async Task SendAnOcppFrameToTheTargetChannel()
    {
        var target = new ChargerConnection(ROUTING_KEY, ConnectionId.ToString(), CONNECTED_AT);

        byte[]? sent = null;
        _publisherMock
            .Setup(s => s.PublishAsync(ROUTING_KEY, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], CancellationToken>((_, bytes, _) => sent = bytes)
            .Returns(Task.CompletedTask);

        await CreateTransport().SendAsync(CLIENT_ID, target, Payload);

        Assert.NotNull(sent);
        var envelope = QueuedMessageResponse.Parser.ParseFrom(sent);

        Assert.Equal(CLIENT_ID, envelope.ClientIdentifier);
        Assert.Equal(CLIENT_ID, envelope.Payload.ClientIdentifier);
        Assert.Equal(CommsMessageType.OcppFrame, envelope.Payload.MessageType);
        Assert.Equal(ConnectionId.ToString(), envelope.Payload.ConnectionIdentifier);
        Assert.Equal(Payload, envelope.Payload.Payload.ToByteArray());
    }

    [Fact]
    public async Task SendToTheConnectionRoutingKeyNotTheCharger()
    {
        const string otherKey = "medinilla.ws.other.response";
        var target = new ChargerConnection(otherKey, ConnectionId.ToString(), CONNECTED_AT);

        await CreateTransport().SendAsync(CLIENT_ID, target, Payload);

        _publisherMock.Verify(
            s => s.PublishAsync(otherKey, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
        _publisherMock.Verify(
            s => s.PublishAsync(ROUTING_KEY, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
