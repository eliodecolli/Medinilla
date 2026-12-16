using Medinilla.Transport.Webhooks.Configuration;
using Medinilla.Transport.Webhooks.Delivery;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Transport.Webhooks;

public static class WebhooksServiceCollectionExtensions
{
    public static IServiceCollection AddWebhooks(
        this IServiceCollection services,
        Action<WebhookOptions> configure)
    {
        var options = new WebhookOptions();
        configure(options);

        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<WebhookSecretResolver>();
        services.AddSingleton<WebhookSubscriptionRegistry>();
        services.AddSingleton<WebhookDispatcher>();
        services.AddSingleton<WebhookDeliveryProcessor>();

        services
            .AddHttpClient(WebhookDispatcher.HttpClientName,
                client => { client.Timeout = TimeSpan.FromSeconds(Math.Max(1, options.HttpTimeoutSeconds)); })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // Endpoints are deployment-controlled; never follow redirects.
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            });

        return services;
    }

    public static IServiceCollection AddWebhookDeliveryWorker(this IServiceCollection services) =>
        services.AddHostedService<WebhookDeliveryWorker>();
}
