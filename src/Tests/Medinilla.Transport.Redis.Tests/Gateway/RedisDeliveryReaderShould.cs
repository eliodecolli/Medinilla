using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Credentials;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text;
using CommsMessage = Medinilla.Transport.Redis.Comms.Comms;

namespace Medinilla.Transport.Redis.Tests.Gateway;

public class RedisDeliveryReaderShould
{
    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";
    private const string CONNECTION_ID = "b2b0e0c6-4c62-4f0c-9a6d-4f5d9f2f9a11";

    private sealed class FakeChargerConnections : IChargerConnections
    {
        private readonly object _gate = new();
        private readonly List<(string ChargerId, string ConnectionId, byte[] Frame)> _sends = [];

        public Func<string, string, byte[], CancellationToken, Task<bool>>? OnSend { get; set; }

        public IReadOnlyList<(string ChargerId, string ConnectionId, byte[] Frame)> Sends
        {
            get { lock (_gate) return _sends.ToList(); }
        }

        public Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
        {
            lock (_gate)
            {
                _sends.Add((chargerId, connectionId, frame));
            }

            return OnSend is not null ? OnSend(chargerId, connectionId, frame, ct) : Task.FromResult(true);
        }

        public Task CloseAsync(string chargerId, string reason, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private readonly Mock<IReceiver> _receiverMock = new();
    private readonly Mock<IInstanceIdentifier> _instanceMock = new();
    private readonly FakeChargerConnections _connections = new();
    private readonly CredentialRequestTracker _credentialRequests = new();

    public RedisDeliveryReaderShould()
    {
        _instanceMock.Setup(i => i.RoutingKey).Returns(ROUTING_KEY);
    }

    private RedisDeliveryReader CreateReader() =>
        new(_receiverMock.Object,
            _instanceMock.Object,
            _connections,
            _credentialRequests,
            NullLogger<RedisDeliveryReader>.Instance);

    private void ReceiverReturns(byte[]? raw)
    {
        _receiverMock
            .Setup(r => r.ReceiveAsync(ROUTING_KEY, It.IsAny<CancellationToken>()))
            .ReturnsAsync(raw);
    }

    private static byte[] BuildResponse(string connectionId, string ocpp)
    {
        var response = new QueuedMessageResponse
        {
            ClientIdentifier = CLIENT_ID,
            Payload = new CommsMessage
            {
                MessageType = CommsMessageType.OcppFrame,
                ClientIdentifier = CLIENT_ID,
                Payload = ByteString.CopyFrom(Encoding.UTF8.GetBytes(ocpp)),
                ConnectionIdentifier = connectionId,
            },
        };
        return response.ToByteArray();
    }

    [Fact]
    public async Task SendAValidResponseToTheMatchingConnection()
    {
        ReceiverReturns(BuildResponse(CONNECTION_ID, "[3,\"req-1\",{}]"));

        var found = await CreateReader().ReadOnceAsync(CancellationToken.None);

        Assert.True(found);
        var send = Assert.Single(_connections.Sends);
        Assert.Equal(CLIENT_ID, send.ChargerId);
        Assert.Equal(CONNECTION_ID, send.ConnectionId);
        Assert.Equal("[3,\"req-1\",{}]", Encoding.UTF8.GetString(send.Frame));
    }

    [Fact]
    public async Task RouteCredentialRepliesToPendingRequestsInsteadOfConnections()
    {
        var record = ChargerCredentialHasher.Create(
            Encoding.UTF8.GetBytes("0123456789abcdef"),
            version: 2);
        var (pending, created) = _credentialRequests.Acquire(CLIENT_ID)!.Value;
        Assert.True(created);
        ReceiverReturns(new QueuedMessageResponse
        {
            ClientIdentifier = CLIENT_ID,
            CredentialReply = new ChargerCredentialReply
            {
                RequestId = pending.RequestId,
                Status = CredentialLookupStatus.Found,
                Record = record.ToProto(),
            },
        }.ToByteArray());

        var found = await CreateReader().ReadOnceAsync(CancellationToken.None);

        Assert.True(found);
        Assert.Empty(_connections.Sends);
        var result = await pending.Completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ChargerCredentialLookupStatus.Found, result.Status);
        Assert.Equal(2, result.Record!.Version);
    }

    [Fact]
    public async Task DropAMalformedResponse()
    {
        ReceiverReturns([0x0A, 0x05, 0x01]);

        var found = await CreateReader().ReadOnceAsync(CancellationToken.None);

        Assert.True(found);
        Assert.Empty(_connections.Sends);
    }

    [Fact]
    public async Task ReturnFalseWhenNothingArrives()
    {
        ReceiverReturns(null);

        var found = await CreateReader().ReadOnceAsync(CancellationToken.None);

        Assert.False(found);
        Assert.Empty(_connections.Sends);
    }

    [Fact]
    public async Task NotThrowWhenSendAsyncThrowsSynchronously()
    {
        ReceiverReturns(BuildResponse(CONNECTION_ID, "[3,\"req-1\",{}]"));
        _connections.OnSend = (_, _, _, _) => throw new InvalidOperationException("boom");

        var found = await CreateReader().ReadOnceAsync(CancellationToken.None);

        Assert.True(found);
        Assert.Single(_connections.Sends);
    }

    [Fact]
    public async Task NotThrowWhenSendAsyncFaults()
    {
        ReceiverReturns(BuildResponse(CONNECTION_ID, "[3,\"req-1\",{}]"));
        _connections.OnSend = (_, _, _, _) => Task.FromException<bool>(new InvalidOperationException("boom"));

        var found = await CreateReader().ReadOnceAsync(CancellationToken.None);

        Assert.True(found);
        Assert.Single(_connections.Sends);
    }

    [Fact]
    public async Task ReturnWithoutWaitingForTheDeliveryToFinish()
    {
        ReceiverReturns(BuildResponse(CONNECTION_ID, "[3,\"req-1\",{}]"));
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connections.OnSend = (_, _, _, _) => pending.Task;

        var found = await CreateReader().ReadOnceAsync(CancellationToken.None);

        Assert.True(found);
        pending.SetResult(true);
    }
}
