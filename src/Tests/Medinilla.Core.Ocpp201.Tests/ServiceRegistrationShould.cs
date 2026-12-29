using Medinilla.Core;
using Medinilla.Core.Ocpp201;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Interfaces;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1.Services;
using Medinilla.Core.Routing;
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

        var factory = scope.ServiceProvider.GetRequiredKeyedService<IOcppActionsFactory>(OcppProtocols.Ocpp201);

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
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IOcppCallRouter) && !d.IsKeyedService);
    }

    [Fact]
    public void RegisterOnlyKeyedProtocolServices()
    {
        var services = new ServiceCollection();
        services.AddOcpp201();

        Type[] keyedOnlyTypes =
        [
            typeof(IOcppCallRouter),
            typeof(IOcppActionsFactory),
            typeof(IOcppChargerCommandFactory),
            typeof(IOcppAction),
            typeof(IOcppChargerCommand),
            typeof(OcppProtocolProfile),
            typeof(IChargerOperations),
        ];

        Assert.DoesNotContain(services, d => !d.IsKeyedService && keyedOnlyTypes.Contains(d.ServiceType));

        using var provider = services.BuildServiceProvider();
        var profile = ((IKeyedServiceProvider)provider)
            .GetRequiredKeyedService<OcppProtocolProfile>(OcppProtocols.Ocpp201);

        Assert.Equal(OcppProtocols.Ocpp201, profile.Name);
        Assert.Equal("FormatViolation", profile.Errors.FormatViolation);
        Assert.Equal("OccurrenceConstraintViolation", profile.Errors.OccurrenceConstraintViolation);
        Assert.True(profile.ReplyToUnknownMessageType);

        var operations = services.Single(d =>
            d.ServiceType == typeof(IChargerOperations) &&
            Equals(d.ServiceKey, OcppProtocols.Ocpp201));
        Assert.Equal(ServiceLifetime.Scoped, operations.Lifetime);
        Assert.Equal(typeof(ChargerOperations), operations.KeyedImplementationType);
    }

    [Fact]
    public void KeepActionsAndCommandsIsolatedBetweenProfiles()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IChargerEventPublisher, NoOpEventPublisher>();
        services.AddMedinillaCore(o =>
            o.ConfigureDbContext = b => b.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddOcpp201();

        const string otherProtocol = "ocpp-other";
        services.AddOcppProtocol(new OcppProtocolProfile(
            otherProtocol,
            new OtherErrorVocabulary(),
            ReplyToUnknownMessageType: false));
        services.AddKeyedScoped<IOcppAction, OtherProfileAction>(otherProtocol);
        services.AddKeyedScoped<IOcppChargerCommand, OtherProfileCommand>(otherProtocol);

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var ocpp201Actions = scope.ServiceProvider.GetRequiredKeyedService<IOcppActionsFactory>(OcppProtocols.Ocpp201);
        var otherActions = scope.ServiceProvider.GetRequiredKeyedService<IOcppActionsFactory>(otherProtocol);
        var ocpp201Commands = scope.ServiceProvider.GetRequiredKeyedService<IOcppChargerCommandFactory>(OcppProtocols.Ocpp201);
        var otherCommands = scope.ServiceProvider.GetRequiredKeyedService<IOcppChargerCommandFactory>(otherProtocol);

        var ocpp201Action = ocpp201Actions.GetAction(OcppActionNames.Heartbeat);
        Assert.NotNull(ocpp201Action);
        Assert.IsNotType<OtherProfileAction>(ocpp201Action);
        Assert.IsType<OtherProfileAction>(otherActions.GetAction(OcppActionNames.Heartbeat));
        Assert.Null(otherActions.GetAction(OcppActionNames.Authorize));

        var ocpp201Command = ocpp201Commands.GetCommand(OcppActionNames.Reset);
        Assert.NotNull(ocpp201Command);
        Assert.IsNotType<OtherProfileCommand>(ocpp201Command);
        Assert.IsType<OtherProfileCommand>(otherCommands.GetCommand(OcppActionNames.Reset));
        Assert.Null(otherCommands.GetCommand(OcppActionNames.GetVariables));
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
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IChargerCommandService));
        Assert.Contains(module, d => d.ServiceType == typeof(IChargerOperations));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IRouterServices));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IChargingStationBootingService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IStatusNotificationService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(ITariffService));
        Assert.DoesNotContain(module, d => d.ServiceType == typeof(IOcppMessageParser));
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
        Assert.DoesNotContain(core, d => d.ServiceType == typeof(IChargerOperations));
        Assert.Contains(core, d => d.ServiceType == typeof(IChargerCommandService));
        Assert.Equal(1, core.Count(d => d.ServiceType == typeof(IOcppMessageParser)));
    }

    private sealed class NoOpEventPublisher : IChargerEventPublisher
    {
        public Task PublishAsync(
            MedinillaHttpEvent httpEvent,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class OtherErrorVocabulary : IOcppErrorVocabulary
    {
        public string FormatViolation => "FormationViolation";
        public string OccurrenceConstraintViolation => "OccurenceConstraintViolation";
    }

    private sealed class OtherProfileAction : IOcppAction
    {
        public string ActionName => OcppActionNames.Heartbeat;

        public Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier) =>
            Task.FromResult(new RpcResult());
    }

    private sealed class OtherProfileCommand : IOcppChargerCommand
    {
        public string Action => OcppActionNames.Reset;

        public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result) =>
            Task.FromResult(new ExecutionOutcome(false, null));
    }
}
