using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Authorization;
using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Events;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Medinilla.Core;

public static class ServiceExtensions
{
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

    public static IServiceCollection AddMedinillaCore(this IServiceCollection services, Action<MedinillaCoreOptions>? configure = null)
    {
        var options = new MedinillaCoreOptions();
        configure?.Invoke(options);

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton(options);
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
                db.UseNpgsql(options.ConnectionString, b => b.MigrationsAssembly("Medinilla.Persistence"));
            });
        }

        AddAuthAlgos(services);

        services.AddScoped<IChargingStationBootingService, ChargingStationBooting>();
        services.AddScoped<IRouterServices, RouterServices>();
        services.AddScoped<IStatusNotificationService, StatusNotificationService>();
        services.AddScoped<IAuthorizationService, AuthorizationService>();
        services.AddScoped<IHeartbeatService, HeartbeatService>();
        services.AddScoped<IIdTokenService, IdTokenService>();
        services.AddScoped<IChargerCommandService, ChargerCommandService>();
        services.AddScoped<ITariffService, TariffService>();
        services.AddScoped<ICommandExecutionService, CommandExecutionService>();
        services.AddScoped<IChargerService, ChargerService>();
        services.AddScoped<ChargerProvisioningService>();
        services.AddScoped<IChargerProvisioningService>(sp => sp.GetRequiredService<ChargerProvisioningService>());
        services.AddScoped<IChargerCredentialRotationService>(sp => sp.GetRequiredService<ChargerProvisioningService>());
        services.AddScoped<IChargerCredentialSource, DatabaseChargerCredentialSource>();
        services.AddScoped<IChargerCredentialLoginReporter, DatabaseChargerCredentialLoginReporter>();
        services.TryAddScoped<IChargerCredentialNotifier, NoOpChargerCredentialNotifier>();

        services.AddScoped<IApplicationEventEmitter, ApplicationEventEmitter>();
        services.AddScoped<BootupEventMapper>();
        services.AddScoped<StatusNotificationEventMapper>();
        services.AddScoped<TransactionLifecycleEventMapper>();
        services.AddScoped<ITransactionRecorder, TransactionRecorder>();
        services.AddScoped<ConflictRetry>();
        services.AddScoped<ChargerRegistrationCompletedEventMapper>();
        services.AddScoped<AuthorizationAlgorithmFactory>();

        return services;
    }
}
