using Medinilla.Core;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp16.Tests;

public class ServiceRegistrationShould
{
    [Fact]
    public void RegisterTheProfileAndAllInboundActionsUnderOcpp16()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IChargerEventPublisher, NoOpEventPublisher>();
        services.AddMedinillaCore(o =>
            o.ConfigureDbContext = b => b.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddOcpp16();

        Type[] keyedOnlyTypes =
        [
            typeof(IOcppCallRouter),
            typeof(IOcppActionsFactory),
            typeof(IOcppChargerCommandFactory),
            typeof(IOcppAction),
            typeof(IOcppChargerCommand),
            typeof(OcppProtocolProfile),
        ];
        Assert.DoesNotContain(services, d => !d.IsKeyedService && keyedOnlyTypes.Contains(d.ServiceType));
        Assert.DoesNotContain(services, d =>
            d.ServiceType == typeof(IChargerOperations) && !d.IsKeyedService);

        var router = services.Single(d =>
            d.ServiceType == typeof(IOcppCallRouter) &&
            Equals(d.ServiceKey, OcppProtocols.Ocpp16));
        Assert.Equal(ServiceLifetime.Scoped, router.Lifetime);
        Assert.Equal(typeof(OcppCallRouter), router.KeyedImplementationType);

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var profile = scope.ServiceProvider.GetRequiredKeyedService<OcppProtocolProfile>(OcppProtocols.Ocpp16);
        Assert.Equal(OcppProtocols.Ocpp16, profile.Name);
        Assert.Equal("FormationViolation", profile.Errors.FormatViolation);
        Assert.Equal("OccurenceConstraintViolation", profile.Errors.OccurrenceConstraintViolation);
        Assert.False(profile.ReplyToUnknownMessageType);

        var factory = scope.ServiceProvider.GetRequiredKeyedService<IOcppActionsFactory>(OcppProtocols.Ocpp16);
        Assert.NotNull(factory.GetAction(OcppActionNames.BootNotification));
        Assert.NotNull(factory.GetAction(OcppActionNames.Heartbeat));
        Assert.NotNull(factory.GetAction(OcppActionNames.StatusNotification));
        Assert.NotNull(factory.GetAction(OcppActionNames.DataTransfer));
        Assert.NotNull(factory.GetAction(OcppActionNames.Authorize));
        Assert.NotNull(factory.GetAction(OcppActionNames.StartTransaction));
        Assert.NotNull(factory.GetAction(OcppActionNames.MeterValues));
        Assert.NotNull(factory.GetAction(OcppActionNames.StopTransaction));
        Assert.Equal(8, services.Count(d =>
            d.ServiceType == typeof(IOcppAction) && Equals(d.ServiceKey, OcppProtocols.Ocpp16)));

        var commands = scope.ServiceProvider.GetRequiredKeyedService<IOcppChargerCommandFactory>(OcppProtocols.Ocpp16);
        Assert.NotNull(commands.GetCommand(OcppActionNames.RemoteStartTransaction));
        Assert.NotNull(commands.GetCommand(OcppActionNames.RemoteStopTransaction));
        Assert.NotNull(commands.GetCommand(OcppActionNames.Reset));
        Assert.NotNull(commands.GetCommand(OcppActionNames.GetConfiguration));
        Assert.NotNull(commands.GetCommand(OcppActionNames.ChangeConfiguration));
        Assert.NotNull(commands.GetCommand(OcppActionNames.UnlockConnector));
        Assert.NotNull(commands.GetCommand(OcppActionNames.ChangeAvailability));
        Assert.NotNull(commands.GetCommand(OcppActionNames.ClearCache));
        Assert.Equal(8, services.Count(d =>
            d.ServiceType == typeof(IOcppChargerCommand) && Equals(d.ServiceKey, OcppProtocols.Ocpp16)));

        var operations = services.Single(d =>
            d.ServiceType == typeof(IChargerOperations) &&
            Equals(d.ServiceKey, OcppProtocols.Ocpp16));
        Assert.Equal(ServiceLifetime.Scoped, operations.Lifetime);
        Assert.Equal(typeof(ChargerOperations), operations.KeyedImplementationType);
    }

    [Fact]
    public void KeepTheOcpp201ModuleUntouched()
    {
        var services = new ServiceCollection();
        services.AddOcpp16();

        Assert.DoesNotContain(services, d =>
            Equals(d.ServiceKey, OcppProtocols.Ocpp201));
        Assert.DoesNotContain(services, d =>
            d.ServiceType.Namespace?.StartsWith("Medinilla.Core.Ocpp201", StringComparison.Ordinal) == true ||
            d.ImplementationType?.Namespace?.StartsWith("Medinilla.Core.Ocpp201", StringComparison.Ordinal) == true);

        Assert.Contains(services, d =>
            d.ServiceType == typeof(Medinilla.Core.DataAccess.Relational.IEntityModelContributor) &&
            d.ImplementationType == typeof(Medinilla.Core.Ocpp16.DataAccess.Relational.Ocpp16EntityModelContributor));
    }

    private sealed class NoOpEventPublisher : IChargerEventPublisher
    {
        public Task PublishAsync(
            MedinillaHttpEvent httpEvent,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
