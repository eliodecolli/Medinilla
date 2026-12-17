using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Services.Tests;

internal static class CompositionTestHelpers
{
    public static IConfiguration Configuration(params (string Key, string? Value)[] values)
    {
        var settings = new Dictionary<string, string?>();
        foreach (var (key, value) in values)
        {
            settings[key] = value;
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    public static IServiceCollection CreateServices() =>
        new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(Configuration());

    public static ServiceProvider BuildProvider(this IServiceCollection services) =>
        services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });

    public static void AssertSingle<T>(this IServiceCollection services) =>
        Assert.Equal(1, services.Count(d => d.ServiceType == typeof(T)));

    public static void AssertSingleKeyed<T>(this IServiceCollection services, object key) =>
        Assert.Equal(1, services.Count(d =>
            d.ServiceType == typeof(T) && d.IsKeyedService && Equals(d.ServiceKey, key)));

    public static void AssertNoUnkeyed<T>(this IServiceCollection services) =>
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(T) && !d.IsKeyedService);

    public static void AssertHostedServices(this IServiceCollection services, params string[] expected)
    {
        var actual = services
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType?.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.OrderBy(name => name, StringComparer.Ordinal).ToArray(), actual);
    }

    public static void AssertSequencingDecorators(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        Assert.Equal(
            "Medinilla.Sequencing.SequencingChargerIngress",
            scope.ServiceProvider.GetRequiredService<IChargerIngress>().GetType().FullName);
        Assert.Equal(
            "Medinilla.Sequencing.SequencingChargerConnections",
            scope.ServiceProvider.GetRequiredService<IChargerConnections>().GetType().FullName);
    }
}
