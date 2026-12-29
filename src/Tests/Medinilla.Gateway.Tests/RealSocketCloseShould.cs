using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net.WebSockets;

namespace Medinilla.Gateway.Tests;

// TestServer sockets do not abort on a cancelled receive as real ones do, so this runs on Kestrel.
public class RealSocketCloseShould
{
    [Fact]
    public async Task TellTheChargerWhyItsConnectionWasClosed()
    {
        var ingress = new FakeChargerIngress();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IChargerIngress>(ingress);
        builder.Services.AddTransient<IOcppMessageQueue>(_ => new FakeMessageQueue());
        builder.Services.AddOcppWebSocketGateway(options =>
        {
            options.AllowAnonymous = true;
            options.AllowInsecureTransport = true;
        });
        await using var app = builder.Build();
        app.UseWebSockets();
        app.MapOcppWebSocketGateway();
        await app.StartAsync();

        using var charger = new ClientWebSocket();
        charger.Options.AddSubProtocol(OcppProtocols.Ocpp16);
        var address = new Uri(app.Urls.Single().Replace("http://", "ws://") + "/ws/station-1");
        await charger.ConnectAsync(address, CancellationToken.None);
        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));
        var receive = charger.ReceiveAsync(new byte[100], CancellationToken.None);

        var close = app.Services.GetRequiredService<IChargerConnections>()
            .CloseAsync("station-1", "Credential revoked");
        var received = await receive.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WebSocketMessageType.Close, received.MessageType);
        Assert.Equal("Credential revoked", received.CloseStatusDescription);

        await charger.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await close.WaitAsync(TimeSpan.FromSeconds(5));
        await TestWebSocket.UntilAsync(() => ingress.Disconnects.Count == 1, "the disconnect");
        await app.StopAsync();
    }
}
