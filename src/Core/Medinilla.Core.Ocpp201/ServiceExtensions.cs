using Medinilla.Core.Abstractions;
using Medinilla.Core.Ocpp201.Actions;
using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.Ocpp201.Commands;
using Medinilla.Core.Ocpp201.Commands.Ocpp201;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.UnitOfWork;
using Medinilla.Core.Ocpp201.Events;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.Logic.Authorization;
using Medinilla.Core.Ocpp201.Logic.Authorization.Algorithms;
using Medinilla.Core.Ocpp201.v1;
using Medinilla.Core.Ocpp201.v1.Services;
using Microsoft.EntityFrameworkCore;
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

    private static void AddAuthAlgos(IServiceCollection services)
    {
        services.AddScoped<IAuthAlgorithm, EvseCheckAlgo>();
        services.AddScoped<IAuthAlgorithm, ExpiryCheckAlgo>();
        services.AddScoped<IAuthAlgorithm, DefaultAuthorization>();
        services.AddScoped<IAuthAlgorithm, LocationCheckAlgo>();
        services.AddScoped<IAuthAlgorithm, DateRangeCheckAlgo>();
        services.AddScoped<IAuthAlgorithm, CreditCheckAlgo>();
        //...add more
    }

    public static IServiceCollection AddOcpp201(this IServiceCollection services, Action<Ocpp201Options>? configure = null)
    {
        var options = new Ocpp201Options();
        configure?.Invoke(options);

        services.AddOcppJson();

        if (options.ConfigureDbContext is not null)
        {
            services.AddDbContext<MedinillaOcppDbContext>(options.ConfigureDbContext);
        }
        else
        {
            services.AddDbContext<MedinillaOcppDbContext>(db =>
            {
                db.UseLazyLoadingProxies();
                db.UseNpgsql(options.ConnectionString, b => b.MigrationsAssembly("Medinilla.Core.Ocpp201"));
            });
        }

        services.AddTransient<CommandExecutionUnitOfWork>();
        services.AddTransient<ChargerConfigUnitOfWork>();

        AddOcppActions(services);
        AddOcppChargerCommands(services);
        AddAuthAlgos(services);

        // add services
        services.AddScoped<IChargingStationBootingService, ChargingStationBooting>();
        services.AddScoped<IRouterServices, RouterServices>();
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<IStatusNotificationService, StatusNotificationService>();
        services.AddScoped<IAuthorizationService, AuthorizationService>();
        services.AddScoped<IHeartbeatService, HeartbeatService>();
        services.AddScoped<ISecurityEventNotificationService, SecurityEventNotificationService>();
        services.AddScoped<IIdTokenService, IdTokenService>();
        services.AddScoped<IConsumptionService, ConsumptionService>();
        services.AddScoped<ITariffService, TariffService>();
        services.AddScoped<ICommandExecutionService, CommandExecutionService>();
        services.AddScoped<IChargerConfigService, ChargerConfigService>();
        services.AddScoped<IChargerService, ChargerService>();
        services.AddScoped<IUnitOfWorkWrapper,  UnitOfWorkWrapper>();

        services.AddScoped<IOcppActionsFactory, OcppActionsFactory>();
        services.AddScoped<IOcppChargerCommandFactory, OcppChargerCommandsFactory>();
        services.AddScoped<IApplicationEventEmitter, ApplicationEventEmitter>();
        services.AddScoped<BootupEventMapper>();
        services.AddScoped<StatusNotificationEventMapper>();
        services.AddScoped<TransactionLifecycleEventMapper>();
        services.AddScoped<ChargerRegistrationCompletedEventMapper>();
        services.AddSingleton<IOcppCallSequencer, OcppCallSequencer>();
        services.AddKeyedScoped<IOcppCallRouter, OcppCallRouter>(OcppProtocols.Ocpp201);
        services.AddScoped<IOcppCallTimeoutSweeper, OcppCallTimeoutSweeper>();
        services.AddScoped<AuthorizationAlgorithmFactory>();

        return services;
    }
}
