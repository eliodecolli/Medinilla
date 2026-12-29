using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Services.Tests;

public class HostStartupShould
{
    // The Development environment validates scopes, so a host that fails here cannot start on a developer machine.
    [Theory]
    [InlineData("core")]
    [InlineData("gateway")]
    [InlineData("webhooks")]
    [InlineData("monolith")]
    public async Task ResolveItsBackgroundServicesWithScopeValidation(string host)
    {
        var services = CompositionTestHelpers.CreateServices();
        var configuration = CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused"),
            ("Redis:Uri", "127.0.0.1:1,abortConnect=false,connectTimeout=100"),
            ("Webhooks:RedisUri", "127.0.0.1:1,abortConnect=false,connectTimeout=100"));
        Configure(host, services, configuration);

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.NotEmpty(provider.GetServices<IHostedService>());
    }

    private static void Configure(string host, IServiceCollection services, IConfiguration configuration)
    {
        switch (host)
        {
            case "core":
                Services.Core.HostComposition.Configure(services, configuration);
                break;
            case "gateway":
                Services.Gateway.HostComposition.Configure(services, configuration);
                break;
            case "webhooks":
                Services.Webhooks.HostComposition.Configure(services, configuration);
                break;
            default:
                Services.Monolith.HostComposition.Configure(services, configuration);
                break;
        }
    }
}
