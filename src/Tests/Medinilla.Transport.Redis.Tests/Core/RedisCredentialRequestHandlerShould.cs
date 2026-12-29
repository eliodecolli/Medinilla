using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using Medinilla.RealTime;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Credentials;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text;
using ProtoLookupStatus = Medinilla.Transport.Redis.Comms.CredentialLookupStatus;

namespace Medinilla.Transport.Redis.Tests.Core;

public class RedisCredentialRequestHandlerShould
{
    private const string CHARGER = "station-1";
    private const string ROUTING_KEY = "medinilla.ws.reply.response";

    private readonly Mock<IChargerCredentialSource> _source = new();
    private readonly Mock<IChargerCredentialCacheWriter> _cache = new();
    private readonly Mock<IMessagePublisher> _publisher = new();
    private byte[]? _published;
    private string? _publishedChannel;

    public RedisCredentialRequestHandlerShould()
    {
        _publisher
            .Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], CancellationToken>((channel, payload, _) =>
            {
                _publishedChannel = channel;
                _published = payload;
            })
            .Returns(Task.CompletedTask);
    }

    private RedisCredentialRequestHandler CreateHandler() =>
        new(_source.Object,
            _cache.Object,
            _publisher.Object,
            NullLogger<RedisCredentialRequestHandler>.Instance);

    private static QueuedMessageRequest Request(string requestId, bool refresh = false) =>
        new()
        {
            ClientIdentifier = CHARGER,
            RoutingKey = ROUTING_KEY,
            CredentialRequest = new ChargerCredentialRequest
            {
                RequestId = requestId,
                Refresh = refresh,
            },
        };

    [Fact]
    public async Task CacheAFoundRecordAndReplyWithTheMatchingRequestId()
    {
        var record = ChargerCredentialHasher.Create(Encoding.UTF8.GetBytes("0123456789abcdef"), version: 2);
        _source
            .Setup(s => s.GetAsync(CHARGER, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ChargerCredentialLookupResult.Found(record));
        _cache
            .Setup(c => c.WriteAsync(CHARGER, record, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await CreateHandler().HandleAsync(Request("req-1", refresh: true));

        _cache.Verify(
            c => c.WriteAsync(CHARGER, record, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(ROUTING_KEY, _publishedChannel);
        var reply = QueuedMessageResponse.Parser.ParseFrom(_published);
        Assert.Equal(CHARGER, reply.ClientIdentifier);
        Assert.Equal("req-1", reply.CredentialReply.RequestId);
        Assert.Equal(ProtoLookupStatus.Found, reply.CredentialReply.Status);
        Assert.Equal(2, reply.CredentialReply.Record.Version);
        Assert.Equal(record.Hash, reply.CredentialReply.Record.Hash.ToByteArray());
    }

    [Fact]
    public async Task ReplyUnknownWithoutCaching()
    {
        _source
            .Setup(s => s.GetAsync(CHARGER, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ChargerCredentialLookupResult.Unknown);

        await CreateHandler().HandleAsync(Request("req-2"));

        _cache.VerifyNoOtherCalls();
        var reply = QueuedMessageResponse.Parser.ParseFrom(_published);
        Assert.Equal("req-2", reply.CredentialReply.RequestId);
        Assert.Equal(ProtoLookupStatus.Unknown, reply.CredentialReply.Status);
        Assert.Null(reply.CredentialReply.Record);
    }
}
