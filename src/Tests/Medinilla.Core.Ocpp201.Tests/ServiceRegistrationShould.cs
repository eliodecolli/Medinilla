using Medinilla.Core.Ocpp201;
using Medinilla.Core.Ocpp201.Actions;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Ocpp201.v1;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp201.Tests;

public class ServiceRegistrationShould
{
    [Fact]
    public void ResolveAllInboundActionsWithTheirRegisteredDependencies()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IChargerEventPublisher, NoOpEventPublisher>();
        services.AddOcpp201(o =>
            o.ConfigureDbContext = b => b.UseInMemoryDatabase(Guid.NewGuid().ToString()));

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var factory = scope.ServiceProvider.GetRequiredService<IOcppActionsFactory>();

        Assert.NotNull(factory.GetAction(OcppActionNames.BootNotification));
        Assert.NotNull(factory.GetAction(OcppActionNames.StatusNotification));
        Assert.NotNull(factory.GetAction(OcppActionNames.Authorize));
        Assert.NotNull(factory.GetAction(OcppActionNames.TransactionEvent));
        Assert.NotNull(factory.GetAction(OcppActionNames.NotifyReport));
        Assert.NotNull(factory.GetAction(OcppActionNames.Heartbeat));
        Assert.NotNull(factory.GetAction(OcppActionNames.SecurityEventNotification));
    }

    [Fact]
    public void RegisterTheCallRouterKeyedScoped()
    {
        var services = new ServiceCollection();

        services.AddOcpp201();

        var router = services.Single(d =>
            d.ServiceType == typeof(IOcppCallRouter) &&
            Equals(d.ServiceKey, OcppProtocols.Ocpp201));

        Assert.Equal(ServiceLifetime.Scoped, router.Lifetime);
        Assert.Equal(typeof(OcppCallRouter), router.KeyedImplementationType);
    }

    private sealed class NoOpEventPublisher : IChargerEventPublisher
    {
        public Task PublishAsync(
            MedinillaHttpEvent httpEvent,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
