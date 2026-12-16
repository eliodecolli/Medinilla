namespace Medinilla.Transport.Webhooks.Configuration;

public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    public int ReadBatchSize { get; set; } = 10;

    public int IdleReadDelayMilliseconds { get; set; } = 500;

    public int ErrorBackoffSeconds { get; set; } = 5;

    public int MaxConcurrency { get; set; } = 8;

    public int HttpTimeoutSeconds { get; set; } = 10;

    public List<WebhookSubscriptionOptions> Subscriptions { get; set; } = [];

    public Dictionary<string, string> Secrets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WebhookSubscriptionOptions
{
    public string Id { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    // Reference to a secret resolved through Webhooks:Secrets:<ref> or the
    // MEDINILLA_WEBHOOK_SECRET_<REF> environment variable.
    public string? SigningSecretRef { get; set; }

    // Exact EventType values this subscription accepts. Empty means all supported event types.
    public List<string>? EventTypes { get; set; }
}