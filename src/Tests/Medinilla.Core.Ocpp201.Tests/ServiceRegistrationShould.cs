using Medinilla.Core;
using Medinilla.Core.Ocpp201;
using Medinilla.Core.Services;
using Medinilla.Core.Ocpp201.Actions;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Ocpp201.Interfaces.Services;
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
        services.AddMedinillaCore(o =>
            o.ConfigureDbContext = b => b.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddOcpp201();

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

    [Fact]
    public void KeepKernelAndModuleServiceRegistrationsSeparate()
    {
        var module = new ServiceCollection();
        module.AddOcpp201();

        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IAuthorizationService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IChargerService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(ICommandExecutionService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IHeartbeatService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IIdTokenService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IRouterServices));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IChargingStationBootingService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IStatusNotificationService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(ITariffService));
        Assert.Contains(module, d => d.ServiceType == typeof(ITransactionService));
        Assert.Contains(module, d => d.ServiceType == typeof(IConsumptionService));
        Assert.Contains(module, d => d.ServiceType == typeof(IChargerConfigService));
        Assert.Contains(module, d => d.ServiceType == typeof(ISecurityEventNotificationService));

        var core = new ServiceCollection();
        core.AddMedinillaCore(o =>
            o.ConfigureDbContext = b => b.UseInMemoryDatabase(Guid.NewGuid().ToString()));

        Assert.DoesNotContain(core, d => d.ServiceType == typeof(ITransactionService));
        Assert.DoesNotContain(core, d => d.ServiceType == typeof(IConsumptionService));
        Assert.DoesNotContain(core, d => d.ServiceType == typeof(IChargerConfigService));
        Assert.DoesNotContain(core, d => d.ServiceType == typeof(ISecurityEventNotificationService));
    }

    private sealed class NoOpEventPublisher : IChargerEventPublisher
    {
        public Task PublishAsync(
            MedinillaHttpEvent httpEvent,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
