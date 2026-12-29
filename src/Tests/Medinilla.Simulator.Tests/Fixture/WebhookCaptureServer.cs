using System.Collections.Concurrent;
using System.Net;
using Medinilla.Core.Abstractions.Events;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Simulator.Tests.Fixture;

internal sealed record CapturedWebhook(MedinillaHttpEvent Event);

internal sealed class WebhookCaptureServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<CapturedWebhook> _events;

    private WebhookCaptureServer(WebApplication app, string url, ConcurrentQueue<CapturedWebhook> events)
    {
        _app = app;
        Url = url;
        _events = events;
    }

    public string Url { get; }

    public IReadOnlyList<CapturedWebhook> Events => _events.ToArray();

    public static async Task<WebhookCaptureServer> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http1));

        var events = new ConcurrentQueue<CapturedWebhook>();
        var app = builder.Build();

        app.MapPost("/webhooks", async context =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            var httpEvent = MedinillaHttpEvent.Parser.ParseFrom(body.ToArray());
            events.Enqueue(new CapturedWebhook(httpEvent));
            context.Response.StatusCode = StatusCodes.Status200OK;
        });

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();

        return new WebhookCaptureServer(app, $"{address}/webhooks", events);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
