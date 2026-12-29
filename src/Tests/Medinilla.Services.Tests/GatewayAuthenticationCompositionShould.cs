using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Core.Services;
using Medinilla.Gateway;
using Medinilla.Services.Monolith;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Medinilla.Services.Tests;

public class GatewayAuthenticationCompositionShould
{
    [Theory]
    [InlineData("monolith")]
    [InlineData("gateway")]
    public void RefuseAllowAnonymousOutsideDevelopment(string host)
    {
        var services = CompositionTestHelpers.CreateServices();
        var configuration = CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused"),
            ("Gateway:AllowAnonymous", "true"));

        Assert.Throws<InvalidOperationException>(() => Configure(host, services, configuration));
    }

    [Theory]
    [InlineData("monolith")]
    [InlineData("gateway")]
    public void RefuseAllowInsecureTransportOutsideDevelopment(string host)
    {
        var services = CompositionTestHelpers.CreateServices();
        var configuration = CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused"),
            ("Gateway:AllowInsecureTransport", "true"));

        Assert.Throws<InvalidOperationException>(() => Configure(host, services, configuration));
    }

    [Theory]
    [InlineData("monolith")]
    [InlineData("gateway")]
    public void BindGatewayOptionsFromTheGatewaySectionInDevelopment(string host)
    {
        var services = CompositionTestHelpers.CreateServices();
        var configuration = CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused"),
            ("ASPNETCORE_ENVIRONMENT", "Development"),
            ("Gateway:AllowAnonymous", "true"),
            ("Gateway:AllowInsecureTransport", "true"),
            ("Gateway:Protocols:0", "ocpp1.6"),
            ("Gateway:TrustedProxies:0", "10.0.0.0/8"));

        Configure(host, services, configuration);

        var options = Assert.IsType<GatewayOptions>(
            Assert.Single(services, d => d.ServiceType == typeof(GatewayOptions)).ImplementationInstance);
        Assert.True(options.AllowAnonymous);
        Assert.True(options.AllowInsecureTransport);
        Assert.Equal(["10.0.0.0/8"], options.TrustedProxies);
        Assert.Equal(["ocpp1.6"], options.Protocols);
    }

    [Fact]
    public void UseTheDatabaseCredentialSourceAndGatewayNotifierInTheMonolith()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused")));

        using var provider = services.BuildProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<DatabaseChargerCredentialSource>(
            scope.ServiceProvider.GetRequiredService<IChargerCredentialSource>());
        Assert.IsType<GatewayChargerCredentialNotifier>(
            scope.ServiceProvider.GetRequiredService<IChargerCredentialNotifier>());
    }

    [Fact]
    public async Task CloseConnectionsFromTheMonolithNotifierOnlyWhenDisconnectIsRequested()
    {
        var connections = new Mock<IChargerConnections>();
        var notifier = new GatewayChargerCredentialNotifier(connections.Object);
        var revoked = new ChargerCredentialRecord(2, true, [], [], 0);

        await notifier.ChangedAsync("station-1", revoked, disconnect: false, CancellationToken.None);
        connections.Verify(
            c => c.CloseAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        await notifier.ChangedAsync("station-1", revoked, disconnect: true, CancellationToken.None);
        connections.Verify(
            c => c.CloseAsync("station-1", "Credential revoked", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task KeepConnectionsThatUsedTheCurrentKeyVersionOnAPasswordChange()
    {
        var connections = new Mock<IChargerConnections>();
        var notifier = new GatewayChargerCredentialNotifier(connections.Object);
        var changed = new ChargerCredentialRecord(3, false, [1], [2], 10, KeyVersion: 2);

        await notifier.ChangedAsync("station-1", changed, disconnect: false, CancellationToken.None);
        connections.Verify(
            c => c.CloseAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        await notifier.ChangedAsync("station-1", changed, disconnect: true, CancellationToken.None);
        connections.Verify(
            c => c.CloseAsync(
                "station-1",
                "Credential changed",
                2,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public void UseTheDatabaseLoginReporterInTheMonolith()
    {
        var services = CompositionTestHelpers.CreateServices();
        HostComposition.Configure(services, CompositionTestHelpers.Configuration(
            ("ConnectionStrings:MedinillaCore", "Host=unused")));

        using var provider = services.BuildProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<DatabaseChargerCredentialLoginReporter>(
            scope.ServiceProvider.GetRequiredService<IChargerCredentialLoginReporter>());
    }

    private static void Configure(
        string host,
        IServiceCollection services,
        IConfiguration configuration)
    {
        if (host == "monolith")
        {
            HostComposition.Configure(services, configuration);
        }
        else
        {
            Services.Gateway.HostComposition.Configure(services, configuration);
        }
    }
}
