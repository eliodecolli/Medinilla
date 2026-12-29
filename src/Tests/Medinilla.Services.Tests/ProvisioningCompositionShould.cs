using Medinilla.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Services.Tests;

public class ProvisioningCompositionShould
{
    [Theory]
    [InlineData("monolith")]
    [InlineData("core")]
    public void RefuseAutoRegistrationOutsideDevelopment(string host)
    {
        var services = CompositionTestHelpers.CreateServices();
        var configuration = CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused"),
            ("Provisioning:AutoRegisterAccountName", "AutoAccount"));

        Assert.Throws<InvalidOperationException>(() => Configure(host, services, configuration));
    }

    [Theory]
    [InlineData("monolith")]
    [InlineData("core")]
    public void BindTheAutoRegistrationAccountNameInDevelopment(string host)
    {
        var services = CompositionTestHelpers.CreateServices();
        var configuration = CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused"),
            ("ASPNETCORE_ENVIRONMENT", "Development"),
            ("Provisioning:AutoRegisterAccountName", "AutoAccount"));

        Configure(host, services, configuration);

        var options = Assert.IsType<MedinillaCoreOptions>(
            Assert.Single(services, d => d.ServiceType == typeof(MedinillaCoreOptions)).ImplementationInstance);
        Assert.Equal("AutoAccount", options.AutoRegisterAccountName);
    }

    private static void Configure(
        string host,
        IServiceCollection services,
        IConfiguration configuration)
    {
        if (host == "monolith")
        {
            Services.Monolith.HostComposition.Configure(services, configuration);
        }
        else
        {
            Services.Core.HostComposition.Configure(services, configuration);
        }
    }
}
