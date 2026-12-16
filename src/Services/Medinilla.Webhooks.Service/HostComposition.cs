using Medinilla.Transport.Redis;
using Medinilla.Transport.Webhooks;
using Medinilla.Transport.Webhooks.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Medinilla.Services.Webhooks;

public static class HostComposition
{
    public static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(configuration);
        services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
        services.AddRedisTransport(o =>
        {
            o.Uri = configuration["Webhooks:RedisUri"] ?? o.Uri;
            o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
            o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
            o.Events.ConsumerGroup = configuration["Webhooks:ConsumerGroup"] ?? o.Events.ConsumerGroup;
            o.Events.ConsumerName = configuration["Webhooks:ConsumerName"];
        }).ForEventConsumer();
        services.AddWebhookDeliveryWorker();
    }
}
