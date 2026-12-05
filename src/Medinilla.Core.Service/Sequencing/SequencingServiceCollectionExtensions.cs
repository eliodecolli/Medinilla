using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Service.Sequencing;

internal static class SequencingServiceCollectionExtensions
{
    public static IServiceCollection AddOcppRedisSequencing(this IServiceCollection services)
    {
        return services;
    }
}
