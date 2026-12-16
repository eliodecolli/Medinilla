using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Gateway.Tests;

public class GatewayRegistrationShould
{
    [Fact]
    public void RegisterConnectionsAndAuthenticatorWithoutHostedServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOcppWebSocketGateway();

        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<ConnectionRegistry>();
        Assert.Same(registry, provider.GetRequiredService<IChargerConnections>());
        Assert.NotNull(provider.GetRequiredService<IChargerAuthenticator>());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
    }
}
