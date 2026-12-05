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
    private const string RESPONSE_QUEUE = "medinilla.ws.deadbeef.response";
    private static readonly Guid ConnectionId = Guid.Parse("b2b0e0c6-4c62-4f0c-9a6d-4f5d9f2f9a11");
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("[2,\"out-1\",\"Reset\",{}]");

    private readonly Mock<ISender> _senderMock = new();
    private readonly Mock<IWebSocketRoutingTable> _routingMock = new();

    private ChargerTransport CreateTransport()
        => new(_senderMock.Object, _routingMock.Object);

    private void GivenChargerIsHostedOn(ChargerRoute? route)
        => _routingMock
            .Setup(r => r.GetRouteAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(route);

    [Fact]
    public async Task LocateTheChargerFromTheRoutingTable()
    {
        GivenChargerIsHostedOn(new ChargerRoute(RESPONSE_QUEUE, ConnectionId));

        var connection = await CreateTransport().LocateAsync(CLIENT_ID);

        Assert.NotNull(connection);
        Assert.Equal(RESPONSE_QUEUE, connection.ResponseQueue);
        Assert.Equal(ConnectionId.ToString(), connection.ConnectionId);
    }

    [Fact]
    public async Task ReturnNullWhenNoInstanceHostsTheCharger()
    {
        GivenChargerIsHostedOn(null);

        var connection = await CreateTransport().LocateAsync(CLIENT_ID);

        Assert.Null(connection);
    }

    [Fact]
    public async Task SendAnOcppFrameToTheTargetQueue()
    {
        var target = new ChargerConnection(RESPONSE_QUEUE, ConnectionId.ToString());

        byte[]? sent = null;
        _senderMock
            .Setup(s => s.SendAsync(RESPONSE_QUEUE, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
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
    public async Task SendToTheConnectionQueueNotTheCharger()
    {
        const string otherQueue = "medinilla.ws.other.response";
        var target = new ChargerConnection(otherQueue, ConnectionId.ToString());

        await CreateTransport().SendAsync(CLIENT_ID, target, Payload);

        _senderMock.Verify(
            s => s.SendAsync(otherQueue, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Once);
        _senderMock.Verify(
            s => s.SendAsync(RESPONSE_QUEUE, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
