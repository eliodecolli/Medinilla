using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Medinilla.Sequencing.Tests;

public class RegistrationShould
{
    [Fact]
    public void ResolveANewQueuePerResolveAndBindOptions()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ocpp:Sequencing:InboundQueueLimit"] = "7",
                ["Ocpp:Sequencing:CallTimeout"] = "00:00:30",
                ["Ocpp:Sequencing:SweepInterval"] = "00:00:02",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);

        services.AddOcppJSequencing(options =>
        {
            options.InboundQueueLimit = 9;
        });

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
        Assert.Equal(1, services.Count(d => d.ServiceType == typeof(IOcppMessageQueue)));

        using var provider = services.BuildServiceProvider();
        var first = provider.GetRequiredService<IOcppMessageQueue>();
        var second = provider.GetRequiredService<IOcppMessageQueue>();
        var options = provider.GetRequiredService<IOptions<OcppJSequencingOptions>>().Value;

        Assert.IsType<OcppJMessageQueue>(first);
        Assert.NotSame(first, second);
        Assert.Equal(TimeSpan.FromSeconds(2), first.SweepInterval);
        Assert.Equal(9, options.InboundQueueLimit);
        Assert.Equal(TimeSpan.FromSeconds(30), options.CallTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2), options.SweepInterval);
    }
}
