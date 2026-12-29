using Medinilla.Core.Abstractions;
using Medinilla.Core.Ocpp16.Actions.Ocpp16;
using Medinilla.Core.Ocpp16.Commands.Ocpp16;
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
    }

    public static IServiceCollection AddOcpp16(this IServiceCollection services)
    {
        services.AddOcppProtocol(new OcppProtocolProfile(
            OcppProtocols.Ocpp16,
            new Ocpp16ErrorVocabulary(),
            ReplyToUnknownMessageType: false));

        AddOcppActions(services);
        AddOcppChargerCommands(services);
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddKeyedScoped<IChargerOperations, ChargerOperations>(OcppProtocols.Ocpp16);

        return services;
    }
}
