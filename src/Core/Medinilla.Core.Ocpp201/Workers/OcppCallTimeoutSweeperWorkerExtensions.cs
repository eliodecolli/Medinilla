using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp201.Workers;

public static class OcppCallTimeoutSweeperWorkerExtensions
{
    public static IServiceCollection AddOcppCallTimeoutSweeperWorker(this IServiceCollection services) =>
        services.AddHostedService<OcppCallTimeoutSweeperWorker>();
}
