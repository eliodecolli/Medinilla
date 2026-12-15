using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Service.Communication;
using Medinilla.Core.Service.Events;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Core.Service.Sequencing;
using Medinilla.Core.Service.Types;
using Medinilla.Core.v1;
using Medinilla.Infrastructure.Events;
using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Service.Tests;

public class ServiceRegistrationShould
{
    private static readonly string? RedisUri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");

    [Fact]
    public async Task ResolveEveryCoreRedisBackedService()
    {
        if (string.IsNullOrWhiteSpace(RedisUri)) return;

        var settingsFile = Path.Combine(Path.GetTempPath(), $"medinilla-di-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsFile, """
        {
          "RequestQueue": "medinilla.core.request"
        }
        """);

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton(CommunicationSettings.FromSettingsFile(settingsFile));
            services.AddCoreRedisBackend();

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var resolved = scope.ServiceProvider;

            Assert.NotNull(resolved.GetRequiredService<IMessagePublisher>());
            Assert.NotNull(resolved.GetRequiredService<IReceiver>());
            Assert.NotNull(resolved.GetRequiredService<ICallStateStore>());
            Assert.NotNull(resolved.GetRequiredService<IOutboundCallQueue>());
            Assert.NotNull(resolved.GetRequiredService<ICoreMessageSource>());
            Assert.NotNull(resolved.GetRequiredService<IChargerLocationStore>());
            Assert.IsType<RedisRoutingTable>(resolved.GetRequiredService<BaseOcppRoutingTable>());
            Assert.IsType<RedisChargerEventPublisher>(resolved.GetRequiredService<IChargerEventPublisher>());
        }
        finally
        {
            if (File.Exists(settingsFile)) File.Delete(settingsFile);
        }
    }
}
