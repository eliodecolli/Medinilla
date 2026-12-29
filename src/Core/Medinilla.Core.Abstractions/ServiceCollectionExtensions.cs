using Medinilla.Core.Abstractions.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Abstractions;

public static class ServiceCollectionExtensions
{
    public static void AddOcppJson(this IServiceCollection services)
    {
        services.AddScoped<IOcppMessageParser, OcppMessageParser>();
    }
}
