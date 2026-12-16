using Medinilla.RealTime.Redis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.RealTime;

public static class RedisServiceCollectionExtensions
{
    public static IServiceCollection AddRedisMessaging(this IServiceCollection services)
    {
        var builder = new ConfigurationBuilder();
        using var stream = typeof(RedisServiceCollectionExtensions).Assembly.GetManifestResourceStream("Medinilla.RealTime.appsettings.json");

        builder.AddJsonStream(stream);
        var config = builder.Build();

        var redisUri = config.GetSection("Redis")["Uri"] ?? "";

        static ConfigurationOptions OptionsFor(string uri, string clientName)
        {
            var options = ConfigurationOptions.Parse(uri);
            options.ClientName = $"{clientName}-{Random.Shared.NextInt64()}";
            return options;
        }

        var producerOptions = OptionsFor(redisUri, RedisUtils.ProducerConnectionMultiplexer);
        var consumerOptions = OptionsFor(redisUri, RedisUtils.ConsumerConnectionMultiplexer);
        var subscriptionOptions = OptionsFor(redisUri, RedisUtils.SubscriptionConnectionMultiplexer);

        services.AddKeyedSingleton(RedisUtils.ProducerConnectionMultiplexer,
            (_, _) => ConnectionMultiplexer.Connect(producerOptions));
        services.AddKeyedSingleton(RedisUtils.ConsumerConnectionMultiplexer,
            (_, _) => ConnectionMultiplexer.Connect(consumerOptions));

        // Lazy: only opened if something actually resolves it, so Core.Service (which
        // has no subscription receiver) never pays for this connection.
        services.AddKeyedSingleton(RedisUtils.SubscriptionConnectionMultiplexer,
            (_, _) => ConnectionMultiplexer.Connect(subscriptionOptions));

        services.AddScoped<IMessagePublisher>(sp => new RedisSender(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ProducerConnectionMultiplexer))
        );

        services.AddScoped<IReceiver>(sp => new RedisReceiver(
            sp.GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ConsumerConnectionMultiplexer),
            sp.GetRequiredService<ILogger<IReceiver>>())
        );

        return services;
    }

    // Requires AddRedisMessaging to have run first. Gets its own multiplexer:
    // the dispatch loop sits in a blocking BLPOP permanently, which would stall
    // every other command sharing that connection.
    public static IServiceCollection AddRedisDeliverySubscription(this IServiceCollection services)
    {
        services.AddSingleton<ISubscriptionReceiver>(sp => new RedisSubscriptionReceiver(
            new RedisReceiver(
                sp.GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.SubscriptionConnectionMultiplexer),
                sp.GetRequiredService<ILogger<IReceiver>>()),
            sp.GetRequiredService<ILogger<RedisSubscriptionReceiver>>()));

        return services;
    }
}
