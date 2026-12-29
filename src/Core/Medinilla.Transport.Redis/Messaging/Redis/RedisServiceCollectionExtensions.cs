using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.RealTime;

public static class RedisServiceCollectionExtensions
{
    public static IServiceCollection AddRedisMessaging(this IServiceCollection services, RedisTransportOptions options)
    {
        static ConfigurationOptions OptionsFor(string uri, string clientName)
        {
            var options = ConfigurationOptions.Parse(uri);
            options.ClientName = $"{clientName}-{Random.Shared.NextInt64()}";
            return options;
        }

        var producerOptions = OptionsFor(options.Uri, RedisUtils.ProducerConnectionMultiplexer);
        var consumerOptions = OptionsFor(options.Uri, RedisUtils.ConsumerConnectionMultiplexer);
        var subscriptionOptions = OptionsFor(options.Uri, RedisUtils.SubscriptionConnectionMultiplexer);

        services.AddKeyedSingleton(RedisUtils.ProducerConnectionMultiplexer,
            (_, _) => ConnectionMultiplexer.Connect(producerOptions));
        services.AddKeyedSingleton(RedisUtils.ConsumerConnectionMultiplexer,
            (_, _) => ConnectionMultiplexer.Connect(consumerOptions));

        // Lazy: only opened if something actually resolves it, so Core.Service (which
        // has no subscription receiver) never pays for this connection.
        services.AddKeyedSingleton(RedisUtils.SubscriptionConnectionMultiplexer,
            (_, _) => ConnectionMultiplexer.Connect(subscriptionOptions));

        services.AddSingleton<IMessagePublisher>(sp => new RedisSender(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ProducerConnectionMultiplexer))
        );

        services.AddSingleton<IReceiver>(sp => new RedisReceiver(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ConsumerConnectionMultiplexer),
            sp.GetRequiredService<ILogger<IReceiver>>())
        );

        return services;
    }
}
