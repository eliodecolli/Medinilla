using Medinilla.RealTime;
using Medinilla.RealTime.Redis;
using Medinilla.WebApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.WebApi.Tests;

public class ServiceRegistrationShould
{
    private static readonly string? RedisUri = Environment.GetEnvironmentVariable("MEDINILLA_REDIS_TEST_URI");

    [Fact]
    public async Task ResolveEveryWebApiRedisBackedService()
    {
        if (string.IsNullOrWhiteSpace(RedisUri)) return;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWebApiRedisBackend();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var resolved = scope.ServiceProvider;

        Assert.NotNull(resolved.GetRequiredService<IMessagePublisher>());
        Assert.NotNull(resolved.GetRequiredService<IReceiver>());
        Assert.NotNull(resolved.GetRequiredService<ISubscriptionReceiver>());
    }
}
