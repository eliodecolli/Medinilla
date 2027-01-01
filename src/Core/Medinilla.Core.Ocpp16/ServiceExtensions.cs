using Medinilla.Core.Abstractions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp16.Actions.Ocpp16;
using Medinilla.Core.Ocpp16.Commands.Ocpp16;
using Medinilla.Core.Ocpp16.DataAccess.Relational;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp16;

public static class ServiceExtensions
{
    private static void AddOcppActions(IServiceCollection services)
    {
        services.AddKeyedScoped<IOcppAction, BootNotificationAction>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppAction, HeartbeatAction>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppAction, StatusNotificationAction>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppAction, DataTransferAction>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppAction, AuthorizeAction>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppAction, StartTransactionAction>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppAction, MeterValuesAction>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppAction, StopTransactionAction>(OcppProtocols.Ocpp16);
    }

    private static void AddOcppChargerCommands(IServiceCollection services)
    {
        services.AddKeyedScoped<IOcppChargerCommand, RemoteStartTransactionCommand>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppChargerCommand, RemoteStopTransactionCommand>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppChargerCommand, ResetCommand>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppChargerCommand, GetConfigurationCommand>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppChargerCommand, ChangeConfigurationCommand>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppChargerCommand, UnlockConnectorCommand>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppChargerCommand, ChangeAvailabilityCommand>(OcppProtocols.Ocpp16);
        services.AddKeyedScoped<IOcppChargerCommand, ClearCacheCommand>(OcppProtocols.Ocpp16);
    }

    public static IServiceCollection AddOcpp16(this IServiceCollection services)
    {
        services.AddOcppProtocol(new OcppProtocolProfile(
            OcppProtocols.Ocpp16,
            new Ocpp16ErrorVocabulary(),
            ReplyToUnknownMessageType: false));
        services.AddScoped<IEntityModelContributor, Ocpp16EntityModelContributor>();

        AddOcppActions(services);
        AddOcppChargerCommands(services);
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<Ocpp16MeterValueMapper>();
        services.AddScoped<Ocpp16SampleStore>();
        services.AddScoped<IOcpp16ConfigurationStore, Ocpp16ConfigurationStore>();
        services.AddScoped<IOcpp16ConfigurationOperations, Ocpp16ConfigurationOperations>();
        services.AddKeyedScoped<IChargerOperations, ChargerOperations>(OcppProtocols.Ocpp16);

        return services;
    }
}
