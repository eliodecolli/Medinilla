using Medinilla.Core.Abstractions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp201.Actions;
using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.Ocpp201.Commands;
using Medinilla.Core.Ocpp201.Commands.Ocpp201;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1;
using Medinilla.Core.Ocpp201.v1.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp201;

public static class ServiceExtensions
{
    private static void AddOcppActions(IServiceCollection services)
    {
        services.AddScoped<IOcppAction, BootNotificationAction>();
        services.AddScoped<IOcppAction, HeartbeatAction>();
        services.AddScoped<IOcppAction, SecurityEventNotificationAction>();
        services.AddScoped<IOcppAction, AuthorizeAction>();
        services.AddScoped<IOcppAction, TransactionEventAction>();
        services.AddScoped<IOcppAction, StatusNotificationAction>();
        services.AddScoped<IOcppAction, NotifyReportAction>();
        //...add more
    }

    private static void AddOcppChargerCommands(IServiceCollection services)
    {
        services.AddScoped<IOcppChargerCommand, SetVariablesCommand>();
        services.AddScoped<IOcppChargerCommand, GetVariablesCommand>();
        services.AddScoped<IOcppChargerCommand, GetBaseReportCommand>();
        services.AddScoped<IOcppChargerCommand, ResetCommand>();
        services.AddScoped<IOcppChargerCommand, RequestStartTransactionCommand>();
        services.AddScoped<IOcppChargerCommand, RequestStopTransactionCommand>();
        //...add more
    }

    public static IServiceCollection AddOcpp201(this IServiceCollection services)
    {
        services.AddOcppJson();
        services.AddScoped<IEntityModelContributor, Ocpp201EntityModelContributor>();

        AddOcppActions(services);
        AddOcppChargerCommands(services);

        // add services
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<ISecurityEventNotificationService, SecurityEventNotificationService>();
        services.AddScoped<IConsumptionService, ConsumptionService>();
        services.AddScoped<IChargerConfigService, ChargerConfigService>();
        services.AddScoped<IUnitOfWorkWrapper, UnitOfWorkWrapper>();

        services.AddScoped<IOcppActionsFactory, OcppActionsFactory>();
        services.AddScoped<IOcppChargerCommandFactory, OcppChargerCommandsFactory>();
        services.AddKeyedScoped<IOcppCallRouter, OcppCallRouter>(OcppProtocols.Ocpp201);

        return services;
    }
}
