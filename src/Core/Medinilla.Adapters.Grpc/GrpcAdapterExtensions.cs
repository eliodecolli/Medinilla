using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Medinilla.Adapters.Grpc.Services;

namespace Medinilla.Adapters.Grpc;

public static class GrpcAdapterExtensions
{
    public static IServiceCollection AddGrpcAdapter(this IServiceCollection services)
    {
        services.AddSingleton<MedinillaGrpc>();
        services.AddSingleton<MedinillaQueryGrpc>();
        services.AddSingleton<ProvisioningGrpc>();
        services.AddGrpc();
        return services;
    }

    public static IEndpointRouteBuilder MapGrpcAdapter(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGrpcService<MedinillaGrpc>();
        endpoints.MapGrpcService<MedinillaQueryGrpc>();
        endpoints.MapGrpcService<ProvisioningGrpc>();
        return endpoints;
    }
}
