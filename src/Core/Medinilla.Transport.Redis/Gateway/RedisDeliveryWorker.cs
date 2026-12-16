using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.Redis.Gateway;

internal sealed class RedisDeliveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IInstanceIdentifier _instance;
    private readonly ILogger<RedisDeliveryWorker> _logger;
    private readonly TimeSpan _backoff;

    public RedisDeliveryWorker(
        IServiceScopeFactory scopeFactory,
        IInstanceIdentifier instance,
        ILogger<RedisDeliveryWorker> logger)
        : this(scopeFactory, instance, logger, TimeSpan.FromSeconds(1))
    {
    }

    internal RedisDeliveryWorker(
        IServiceScopeFactory scopeFactory,
        IInstanceIdentifier instance,
        ILogger<RedisDeliveryWorker> logger,
        TimeSpan backoff)
    {
        _scopeFactory = scopeFactory;
        _instance = instance;
        _logger = logger;
        _backoff = backoff;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Subscription receiver listening on {Channel}", _instance.RoutingKey);

        using var scope = _scopeFactory.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<RedisDeliveryReader>();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await reader.ReadOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Delivery read failed on {Channel}. Backing off.", _instance.RoutingKey);
                try
                {
                    await Task.Delay(_backoff, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
