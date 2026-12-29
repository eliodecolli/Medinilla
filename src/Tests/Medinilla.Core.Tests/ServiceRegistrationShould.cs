using Medinilla.Core;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Events;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Medinilla.Core.Tests;

public class ServiceRegistrationShould
{
    [Fact]
    public void RegisterEveryKernelServiceOnceAndResolveIt()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IChargerEventPublisher, NoOpEventPublisher>();
        services.AddSingleton(Mock.Of<IChargerRouteTable>());
        services.AddMedinillaCore(o =>
            o.ConfigureDbContext = b => b.UseInMemoryDatabase(Guid.NewGuid().ToString()));

        Type[] singleServices =
        [
            typeof(MedinillaOcppDbContext),
            typeof(IAuthorizationService),
            typeof(IChargerService),
            typeof(IChargerProvisioningService),
            typeof(IChargerCredentialRotationService),
            typeof(IChargerCredentialSource),
            typeof(IChargerCredentialLoginReporter),
            typeof(IChargerCredentialNotifier),
            typeof(ICommandExecutionService),
            typeof(IHeartbeatService),
            typeof(IIdTokenService),
            typeof(IChargerCommandService),
            typeof(IRouterServices),
            typeof(IChargingStationBootingService),
            typeof(IStatusNotificationService),
            typeof(ITariffService),
            typeof(IApplicationEventEmitter),
            typeof(BootupEventMapper),
            typeof(StatusNotificationEventMapper),
            typeof(TransactionLifecycleEventMapper),
            typeof(ChargerRegistrationCompletedEventMapper),
            typeof(AuthorizationAlgorithmFactory),
        ];

        foreach (var serviceType in singleServices)
        {
            Assert.Equal(1, services.Count(d => d.ServiceType == serviceType));
        }

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        foreach (var serviceType in singleServices)
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService(serviceType));
        }
    }

    private sealed class NoOpEventPublisher : IChargerEventPublisher
    {
        public Task PublishAsync(MedinillaHttpEvent httpEvent, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
