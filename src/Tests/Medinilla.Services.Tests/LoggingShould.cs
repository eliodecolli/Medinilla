using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Medinilla.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Medinilla.Services.Tests;

public class LoggingShould
{
    [Fact]
    public async Task PushToLokiWithLabelsAndTenant()
    {
        await using var listener = new LokiListener();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:MinimumLevel:Default"] = "Debug",
                ["Serilog:WriteTo:Loki:Args:uri"] = listener.Uri,
                ["Serilog:WriteTo:Loki:Args:tenant"] = "tenant-a",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddMedinillaLogging(
            configuration,
            new TestHostEnvironment { EnvironmentName = "Staging" },
            "Medinilla.WebApi");

        using (var provider = services.BuildServiceProvider())
        {
            provider.GetRequiredService<ILoggerFactory>()
                .CreateLogger("Medinilla.Tests")
                .LogWarning("loki message");
        }

        var request = await listener.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(request);
        Assert.Equal("/loki/api/v1/push", request!.Path);
        Assert.Equal("tenant-a", request.Tenant);
        using var payload = JsonDocument.Parse(request.Body);
        var stream = payload.RootElement
            .GetProperty("streams")[0]
            .GetProperty("stream");
        Assert.Equal("Medinilla.WebApi", stream.GetProperty("app").GetString());
        Assert.Equal("staging", stream.GetProperty("env").GetString());
    }

    [Fact]
    public void WriteWebhooksServiceLogsToFile()
    {
        var folder = Directory.CreateTempSubdirectory("medinilla-logs-").FullName;
        try
        {
            var settingsPath = WebhooksSettings();
            var rawConfiguration = new ConfigurationBuilder()
                .AddJsonFile(settingsPath)
                .Build();
            Assert.Null(rawConfiguration["Logging:LogLevel:Default"]);
            Assert.Equal("Information", rawConfiguration["Serilog:MinimumLevel:Default"]);
            Assert.Equal("logs/webhooks-.log", rawConfiguration["Serilog:WriteTo:File:Args:path"]);
            Assert.Equal("Day", rawConfiguration["Serilog:WriteTo:File:Args:rollingInterval"]);
            Assert.Equal("14", rawConfiguration["Serilog:WriteTo:File:Args:retainedFileCountLimit"]);

            var merged = MedinillaLogging.WithLoggingDefaults(
                rawConfiguration, new TestHostEnvironment(), "Medinilla.Webhooks.Service");
            Assert.Equal("Information", merged["Serilog:MinimumLevel:Default"]);
            Assert.Equal("Console", merged["Serilog:WriteTo:Console:Name"]);
            Assert.Equal("GrafanaLoki", merged["Serilog:WriteTo:Loki:Name"]);

            var configuration = new ConfigurationBuilder()
                .AddJsonFile(settingsPath)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Serilog:WriteTo:Loki:Args:uri"] = "http://127.0.0.1:1",
                    ["Serilog:WriteTo:File:Args:path"] = Path.Combine(folder, "webhooks-.log"),
                })
                .Build();
            var services = new ServiceCollection();
            services.AddMedinillaLogging(
                configuration,
                new TestHostEnvironment { EnvironmentName = "Production" },
                "Medinilla.Webhooks.Service");

            using (var provider = services.BuildServiceProvider())
            {
                var factory = provider.GetRequiredService<ILoggerFactory>();
                factory.CreateLogger("Medinilla.Transport.Webhooks.WebhookDeliveryWorker")
                    .LogInformation("delivery info");
                var httpClient = factory.CreateLogger("System.Net.Http.HttpClient.ClientHandler");
                httpClient.LogInformation("http info");
                httpClient.LogWarning("http warning");
                factory.CreateLogger("Medinilla.Tests").LogDebug("debug hidden");
            }

            var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(folder, "webhooks-*.log")));
            Assert.Collection(lines,
                line => Assert.EndsWith("delivery info", line),
                line => Assert.EndsWith("http warning", line));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task PushMonolithWebhookLogsToLoki()
    {
        var folder = Directory.CreateTempSubdirectory("medinilla-logs-").FullName;
        try
        {
            await using var listener = new LokiListener();
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(WebhooksSettings().Replace("Medinilla.Webhooks.Service", "Medinilla.Monolith"))
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Serilog:WriteTo:Webhooks:Args:configureLogger:WriteTo:0:Args:path"] = Path.Combine(folder, "webhooks-.log"),
                    ["Serilog:WriteTo:Loki:Args:uri"] = listener.Uri,
                })
                .Build();
            var services = new ServiceCollection();
            services.AddMedinillaLogging(
                configuration,
                new TestHostEnvironment(),
                "Medinilla.Monolith");

            using (var provider = services.BuildServiceProvider())
            {
                provider.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Medinilla.Transport.Webhooks.WebhookDeliveryWorker")
                    .LogWarning("webhook delivery failed");
            }

            var request = await listener.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(request);
            Assert.Contains("webhook delivery failed", request!.Body);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string WebhooksSettings()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var path = Path.Combine(
                folder.FullName,
                "Services",
                "Medinilla.Webhooks.Service",
                "appsettings.json");
            if (File.Exists(path))
            {
                return path;
            }

            folder = folder.Parent;
        }

        throw new InvalidOperationException("The webhooks service's appsettings.json was not found.");
    }

    internal sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "Medinilla.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed record LokiRequest(string Path, string? Tenant, string Body);

    private sealed class LokiListener : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task<LokiRequest> _requestTask;
        private readonly CancellationTokenSource _dispose = new();

        public LokiListener()
        {
            Uri = $"http://127.0.0.1:{FreePort()}";
            _listener.Prefixes.Add($"{Uri}/");
            _listener.Start();
            _requestTask = AcceptAsync();
        }

        public string Uri { get; }

        public async Task<LokiRequest?> WaitAsync(TimeSpan timeout)
        {
            var completed = await Task.WhenAny(_requestTask, Task.Delay(timeout));
            return completed == _requestTask ? await _requestTask : null;
        }

        private async Task<LokiRequest> AcceptAsync()
        {
            var context = await _listener.GetContextAsync().WaitAsync(_dispose.Token);
            try
            {
                using var buffer = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(buffer);
                var body = buffer.ToArray();
                if (string.Equals(
                    context.Request.Headers["Content-Encoding"],
                    "gzip",
                    StringComparison.OrdinalIgnoreCase))
                {
                    using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
                    using var decompressed = new MemoryStream();
                    await gzip.CopyToAsync(decompressed);
                    body = decompressed.ToArray();
                }

                return new LokiRequest(
                    context.Request.Url?.AbsolutePath ?? string.Empty,
                    context.Request.Headers["X-Scope-OrgID"],
                    Encoding.UTF8.GetString(body));
            }
            finally
            {
                context.Response.StatusCode = 204;
                context.Response.Close();
            }
        }

        private static int FreePort()
        {
            using var tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            return ((IPEndPoint)tcp.LocalEndpoint).Port;
        }

        public async ValueTask DisposeAsync()
        {
            _dispose.Cancel();
            _listener.Abort();
            _listener.Close();
            try
            {
                await _requestTask;
            }
            catch
            {
            }

            _dispose.Dispose();
        }
    }
}
