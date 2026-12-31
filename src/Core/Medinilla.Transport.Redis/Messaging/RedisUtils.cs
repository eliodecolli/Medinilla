namespace Medinilla.Transport.Redis.Messaging;

public static class RedisUtils
{
    public static string BuildChannelName(string prefix, string id)
    {
        return $"{prefix}-{id}";
    }

    public static string ProducerConnectionMultiplexer => "medinilla.producer";

    public static string ConsumerConnectionMultiplexer => "medinilla.consumer";

    // Used for Redis pub/sub: gateways listen here for credential disconnects.
    public static string SubscriptionConnectionMultiplexer => "medinilla.subscription";
}
