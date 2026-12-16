using Medinilla.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Transport.InProcess;

internal sealed class InProcessReadyWorker : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly InProcessReadyReader _reader;
    private readonly ILogger<InProcessReadyWorker> _logger;

    public InProcessReadyWorker(
        IServiceProvider serviceProvider,
        InProcessReadyReader reader,
        ILogger<InProcessReadyWorker> logger)
    {
        _serviceProvider = serviceProvider;
        _reader = reader;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            string chargerId;

            try
            {
                chargerId = await _reader.ReadAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "InProcess ready: error reading the ready channel");
                continue;
            }

            _ = Task.Run(() => DispatchAsync(chargerId));
        }
    }

    private async Task DispatchAsync(string chargerId)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp201);
            _logger.LogInformation("[ready]: charger {charger}", chargerId);
            await router.DispatchReadyAsync(chargerId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "InProcess ready: error dispatching ready for charger {ChargerId}", chargerId);
        }
    }
}
