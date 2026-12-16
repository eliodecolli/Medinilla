using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Redis;

public sealed class RedisTransportBuilder
{
    internal RedisTransportBuilder(IServiceCollection services, RedisTransportOptions options)
    {
        Services = services;
        Options = options;
    }

    public IServiceCollection Services { get; }

    internal RedisTransportOptions Options { get; }

    public RedisTransportBuilder ForGateway() { Gateway.GatewayRole.Register(Services, Options); return this; }
    public RedisTransportBuilder ForCore() { Core.CoreRole.Register(Services, Options); return this; }
    public RedisTransportBuilder ForEventPublisher() { Events.EventPublisherRole.Register(Services, Options); return this; }
    public RedisTransportBuilder ForEventConsumer() { Events.EventConsumerRole.Register(Services, Options); return this; }
}
