using Medinilla.Core.Abstractions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.Ocpp201.Commands.Ocpp201;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1.Services;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp201;

public static class ServiceExtensions
{
    private static void AddOcppActions(IServiceCollection services)
    {
        services.AddKeyedScoped<IOcppAction, BootNotificationAction>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppAction, HeartbeatAction>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppAction, SecurityEventNotificationAction>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppAction, AuthorizeAction>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppAction, TransactionEventAction>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppAction, StatusNotificationAction>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppAction, NotifyReportAction>(OcppProtocols.Ocpp201);
        //...add more
    }

    private static void AddOcppChargerCommands(IServiceCollection services)
    {
        services.AddKeyedScoped<IOcppChargerCommand, SetVariablesCommand>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppChargerCommand, GetVariablesCommand>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppChargerCommand, GetBaseReportCommand>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppChargerCommand, ResetCommand>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppChargerCommand, RequestStartTransactionCommand>(OcppProtocols.Ocpp201);
        services.AddKeyedScoped<IOcppChargerCommand, RequestStopTransactionCommand>(OcppProtocols.Ocpp201);
        //...add more
    }

    public static IServiceCollection AddOcpp201(this IServiceCollection services)
    {
        services.AddOcppProtocol(new OcppProtocolProfile(
            OcppProtocols.Ocpp201,
            new Ocpp201ErrorVocabulary(),
            ReplyToUnknownMessageType: true));
        services.AddScoped<IEntityModelContributor, Ocpp201EntityModelContributor>();

        AddOcppActions(services);
        AddOcppChargerCommands(services);

        // add services
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<ISecurityEventNotificationService, SecurityEventNotificationService>();
        services.AddScoped<IConsumptionService, ConsumptionService>();
        services.AddScoped<IChargerConfigService, ChargerConfigService>();
        services.AddScoped<IUnitOfWorkWrapper, UnitOfWorkWrapper>();
        services.AddKeyedScoped<IChargerOperations, ChargerOperations>(OcppProtocols.Ocpp201);

        return services;
    }
}
