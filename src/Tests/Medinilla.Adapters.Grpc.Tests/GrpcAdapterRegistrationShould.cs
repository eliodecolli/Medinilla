using Medinilla.Adapters.Grpc.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Adapters.Grpc.Tests;

public class GrpcAdapterRegistrationShould
{
    [Fact]
    public void ResolveAllGrpcServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGrpcAdapter();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<MedinillaGrpc>());
        Assert.NotNull(provider.GetRequiredService<Ocpp16Grpc>());
        Assert.NotNull(provider.GetRequiredService<MedinillaQueryGrpc>());
        Assert.NotNull(provider.GetRequiredService<ProvisioningGrpc>());
    }

    [Fact]
    public void RegisterNoHostedServices()
    {
        var baseline = new ServiceCollection();
        baseline.AddLogging();
        baseline.AddGrpc();
        var expected = baseline
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType)
            .ToList();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddGrpcAdapter();
        var actual = services
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType)
            .ToList();

        Assert.Equal(expected, actual);
    }
}
