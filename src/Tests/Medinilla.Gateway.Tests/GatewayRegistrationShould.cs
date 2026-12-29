using Medinilla.Core.Abstractions.Security;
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

    [Fact]
    public async Task UseBasicAuthenticationAndAnUnavailableSourceByDefault()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOcppWebSocketGateway();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        Assert.IsType<BasicChargerAuthenticator>(provider.GetRequiredService<IChargerAuthenticator>());

        using var scope = provider.CreateScope();
        var source = scope.ServiceProvider.GetRequiredService<IChargerCredentialSource>();
        var result = await source.GetAsync("station-1", refresh: false, CancellationToken.None);
        Assert.Equal(ChargerCredentialLookupStatus.Unavailable, result.Status);
    }

    [Fact]
    public void UseAllowAllOnlyWhenAllowAnonymousIsConfigured()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOcppWebSocketGateway(o => o.AllowAnonymous = true);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<AllowAllChargerAuthenticator>(provider.GetRequiredService<IChargerAuthenticator>());
    }

    [Fact]
    public void KeepAnAlreadyRegisteredCredentialSource()
    {
        var source = new FakeChargerCredentialSource();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IChargerCredentialSource>(_ => source);
        services.AddOcppWebSocketGateway();

        Assert.Single(services, d => d.ServiceType == typeof(IChargerCredentialSource));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Same(source, scope.ServiceProvider.GetRequiredService<IChargerCredentialSource>());
    }
}
