using Medinilla.Core.Abstractions.Events;

namespace Medinilla.Transport.Redis;

public sealed class RedisTransportOptions
{
    public string Uri { get; set; } = "localhost:6379";
    // Legacy key name in host config is RequestQueue; hosts map it here.
    public string WorkQueue { get; set; } = "medinilla.core.request";
    public TimeSpan CredentialTtl { get; set; } = TimeSpan.FromMinutes(10);
    public TimeSpan CredentialRequestTimeout { get; set; } = TimeSpan.FromSeconds(3);
    public RedisEventOptions Events { get; set; } = new();
}

public sealed class RedisEventOptions
{
    public string Stream { get; set; } = WebhookEventTransport.EventsStream;
    public string PayloadField { get; set; } = WebhookEventTransport.PayloadField;
    public string ConsumerGroup { get; set; } = "medinilla.webhooks";
    // Null means a unique name per process, so replicas don't share a group member.
    public string? ConsumerName { get; set; }
}
