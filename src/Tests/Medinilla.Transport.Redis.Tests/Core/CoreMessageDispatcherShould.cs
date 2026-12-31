using Medinilla.Core.Abstractions;
using Google.Protobuf;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.RealTime;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Credentials;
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

    private readonly Mock<ILogger<CoreMessageDispatcher>> _loggerMock = new();
    private readonly Mock<IOcppCallRouter> _routerMock = new();

    private readonly ServiceProvider _serviceProvider;

    public CoreMessageDispatcherShould()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKeyedScoped<IOcppCallRouter>(OcppProtocols.Ocpp201, (_, _) => _routerMock.Object);
        services.AddScoped<OcppCommsHandler>();
        _serviceProvider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        GC.SuppressFinalize(this);
    }

    private CoreMessageDispatcher CreateDispatcher()
        => new(_serviceProvider, _loggerMock.Object);

    private static QueuedMessageRequest Work(
        CommsMessageType type,
        byte[] payload,
        string connectionId = CONNECTION_ID,
        string routingKey = ROUTING_KEY,
        string protocol = OcppProtocols.Ocpp201)
        => new QueuedMessageRequest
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
        };

    [Fact]
    public async Task DispatchCommsToTheOcppCommsHandler()
    {
        _routerMock
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await CreateDispatcher().DispatchAsync(
            Work(CommsMessageType.OcppFrame, Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]")));

        _routerMock.Verify(
            r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DispatchCredentialRequestsBeforeTheProtocolCheck()
    {
        const string requestId = "cred-req-1";
        var record = ChargerCredentialHasher.Create(
            Encoding.UTF8.GetBytes("0123456789abcdef"),
            version: 3);
        var source = new Mock<IChargerCredentialSource>();
        source
            .Setup(s => s.GetAsync(CLIENT_ID, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ChargerCredentialLookupResult.Found(record));
        var cache = new Mock<IChargerCredentialCacheWriter>();
        cache
            .Setup(c => c.WriteAsync(CLIENT_ID, record, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var publisher = new Mock<IMessagePublisher>();
        string? channel = null;
        byte[]? published = null;
        publisher
            .Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], CancellationToken>((target, payload, _) =>
            {
                channel = target;
                published = payload;
            })
            .Returns(Task.CompletedTask);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IChargerCredentialSource>(_ => source.Object);
        services.AddSingleton<IChargerCredentialCacheWriter>(cache.Object);
        services.AddScoped<IMessagePublisher>(_ => publisher.Object);
        services.AddScoped<RedisCredentialRequestHandler>();
        using var provider = services.BuildServiceProvider();
        var dispatcher = new CoreMessageDispatcher(provider, _loggerMock.Object);

        await dispatcher.DispatchAsync(new QueuedMessageRequest
        {
            ClientIdentifier = CLIENT_ID,
            RoutingKey = ROUTING_KEY,
            CredentialRequest = new ChargerCredentialRequest
            {
                RequestId = requestId,
                Refresh = true,
            },
        });

        Assert.Equal(ROUTING_KEY, channel);
        var reply = QueuedMessageResponse.Parser.ParseFrom(published);
        Assert.Equal(requestId, reply.CredentialReply.RequestId);
        Assert.Equal(CredentialLookupStatus.Found, reply.CredentialReply.Status);
        Assert.Equal(3, reply.CredentialReply.Record.Version);
        cache.Verify(
            c => c.WriteAsync(CLIENT_ID, record, It.IsAny<CancellationToken>()), Times.Once);
        _routerMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DispatchAKeyLoginReportToTheCredentialRotationService()
    {
        var rotations = new Mock<IChargerCredentialRotationService>();
        rotations
            .Setup(r => r.PromotePendingKeyAsync(CLIENT_ID, 3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var services = new ServiceCollection();
        services.AddScoped<IChargerCredentialRotationService>(_ => rotations.Object);
        services.AddScoped<KeyLoginReportHandler>();
        using var provider = services.BuildServiceProvider();
        var dispatcher = new CoreMessageDispatcher(provider, _loggerMock.Object);

        await dispatcher.DispatchAsync(new QueuedMessageRequest
        {
            ClientIdentifier = CLIENT_ID,
            RoutingKey = ROUTING_KEY,
            KeyLoginReport = new ChargerKeyLoginReport { KeyVersion = 3 },
        });

        rotations.Verify(
            r => r.PromotePendingKeyAsync(CLIENT_ID, 3, It.IsAny<CancellationToken>()),
            Times.Once);
        _routerMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task LogAnErrorWhenTheRotationServiceIsMissing()
    {
        var services = new ServiceCollection();
        services.AddScoped<KeyLoginReportHandler>();
        using var provider = services.BuildServiceProvider();
        var dispatcher = new CoreMessageDispatcher(provider, _loggerMock.Object);

        await dispatcher.DispatchAsync(new QueuedMessageRequest
        {
            ClientIdentifier = CLIENT_ID,
            RoutingKey = ROUTING_KEY,
            KeyLoginReport = new ChargerKeyLoginReport { KeyVersion = 3 },
        });

        _loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task LogTheChargerIdWhenAHandlerThrows()
    {
        var rotations = new Mock<IChargerCredentialRotationService>();
        rotations
            .Setup(r => r.PromotePendingKeyAsync(CLIENT_ID, 3, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("rotation failed"));
        var services = new ServiceCollection();
        services.AddScoped<IChargerCredentialRotationService>(_ => rotations.Object);
        services.AddScoped<KeyLoginReportHandler>();
        using var provider = services.BuildServiceProvider();
        var dispatcher = new CoreMessageDispatcher(provider, _loggerMock.Object);
        var request = new QueuedMessageRequest
        {
            ClientIdentifier = CLIENT_ID,
            RoutingKey = ROUTING_KEY,
            KeyLoginReport = new ChargerKeyLoginReport { KeyVersion = 3 },
        };

        await dispatcher.DispatchAsync(request);

        _loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((message, _) =>
                message.ToString()!.Contains(CLIENT_ID)),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }
}
