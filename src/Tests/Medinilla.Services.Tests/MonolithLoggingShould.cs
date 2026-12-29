using Medinilla.Core.Services;
using Medinilla.Logging;
using Medinilla.Transport.Webhooks.Delivery;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Events;

namespace Medinilla.Services.Tests;

public class MonolithLoggingShould
{
    private const string Loggers = "Serilog:WriteTo";
    private const string Sink = "Args:configureLogger:WriteTo:0";

    [Fact]
    public void KeepWebhookLogsInTheirOwnFile()
    {
        var folder = Directory.CreateTempSubdirectory("medinilla-logs-").FullName;
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(MonolithSettings())
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"{Loggers}:Console:{Sink}:Name"] = "File",
                    [$"{Loggers}:Console:{Sink}:Args:path"] = Path.Combine(folder, "console.log"),
                    [$"{Loggers}:Loki:Args:uri"] = "http://127.0.0.1:1",
                    [$"{Loggers}:Webhooks:{Sink}:Args:path"] = Path.Combine(folder, "webhooks-.log"),
                })
                .Build();

            using (var logger = new LoggerConfiguration().ReadFrom.Configuration(MedinillaLogging.WithLoggingDefaults(
                configuration, new LoggingShould.TestHostEnvironment(), "Medinilla.Monolith")).CreateLogger())
            {
                var webhooks = logger.ForContext<WebhookDispatcher>();
                webhooks.Warning("webhook failure");
                webhooks.Debug("webhook detail");
                logger.ForContext<TransactionRecorder>().Warning("core message");
                logger.Warning("message without a source");
                logger.ForContext("SourceContext", "System.Net.Http.HttpClient.medinilla-webhooks.ClientHandler")
                    .Write(LogEventLevel.Information, "http request");
            }

            var console = File.ReadAllLines(Path.Combine(folder, "console.log"));
            var file = File.ReadAllLines(Assert.Single(Directory.GetFiles(folder, "webhooks-*.log")));

            Assert.Collection(console,
                line => Assert.EndsWith("core message", line),
                line => Assert.EndsWith("message without a source", line));
            Assert.EndsWith("webhook failure", Assert.Single(file));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string MonolithSettings()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var path = Path.Combine(folder.FullName, "Services", "Medinilla.Monolith", "appsettings.json");
            if (File.Exists(path))
            {
                return path;
            }

            folder = folder.Parent;
        }

        throw new InvalidOperationException("The monolith's appsettings.json was not found.");
    }
}
