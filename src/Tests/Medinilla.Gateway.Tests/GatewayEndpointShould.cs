using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace Medinilla.Gateway.Tests;

public class GatewayEndpointShould
{
    private const string TEST_CLIENT_ID = "TEST-CHARGER-001";

    private sealed class StubAuthenticator(ChargerAuthenticationResult result) : IChargerAuthenticator
    {
        public Task<ChargerAuthenticationResult> AuthenticateAsync(string chargerId, HttpContext context, CancellationToken ct = default)
            => Task.FromResult(result);
    }

    private static TestServer CreateServer(
        FakeChargerIngress ingress,
        IChargerAuthenticator? authenticator = null,
        Action<GatewayOptions>? configure = null)
    {
        var builder = new WebHostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddRouting();
                services.AddSingleton<IChargerIngress>(ingress);
                services.AddTransient<IOcppMessageQueue>(_ => new FakeMessageQueue());
                if (authenticator is not null)
                {
                    services.AddSingleton(authenticator);
                }
                services.AddOcppWebSocketGateway(options =>
                {
                    options.AllowAnonymous = true;
                    options.AllowInsecureTransport = true;
                    configure?.Invoke(options);
                });
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseWebSockets();
                app.UseEndpoints(endpoints => endpoints.MapOcppWebSocketGateway());
            });

        return new TestServer(builder);
    }

    [Fact]
    public async Task Return400ForPlainGet()
    {
        using var server = CreateServer(new FakeChargerIngress());
        using var client = server.CreateClient();

        var response = await client.GetAsync($"/ws/{TEST_CLIENT_ID}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Only websocket connections are allowed.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Return401WhenAuthenticatorRejects()
    {
        using var server = CreateServer(new FakeChargerIngress(), new StubAuthenticator(ChargerAuthenticationResult.Rejected));
        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{TEST_CLIENT_ID}"), CancellationToken.None));

        Assert.Contains("401", ex.Message);
    }

    [Theory]
    [InlineData(OcppProtocols.Ocpp201)]
    [InlineData(OcppProtocols.Ocpp16)]
    public async Task ConnectWithTheRequestedSubprotocolAndChargerId(string protocol)
    {
        var ingress = new FakeChargerIngress();
        using var server = CreateServer(ingress);

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
            request.Headers["Sec-WebSocket-Protocol"] = protocol;

        using var ws = await wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{TEST_CLIENT_ID}"), CancellationToken.None);

        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));

        var session = Assert.Single(ingress.Connects);
        Assert.Equal(TEST_CLIENT_ID, session.ChargerId);
        Assert.Equal(protocol, session.Protocol);

        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [Fact]
    public async Task PreferTheGatewayOrderOverTheOfferedOrder()
    {
        var ingress = new FakeChargerIngress();
        using var server = CreateServer(
            ingress,
            configure: options => options.Protocols = [OcppProtocols.Ocpp16, OcppProtocols.Ocpp201]);

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
            request.Headers["Sec-WebSocket-Protocol"] = $"{OcppProtocols.Ocpp201}, {OcppProtocols.Ocpp16}";

        using var ws = await wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{TEST_CLIENT_ID}"), CancellationToken.None);

        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));

        var session = Assert.Single(ingress.Connects);
        Assert.Equal(OcppProtocols.Ocpp16, session.Protocol);
        Assert.Equal(OcppProtocols.Ocpp16, ws.SubProtocol);

        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [Fact]
    public async Task CloseWithoutASubprotocolWhenNoOfferedProtocolMatches()
    {
        var ingress = new FakeChargerIngress();
        using var server = CreateServer(ingress);

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
            request.Headers["Sec-WebSocket-Protocol"] = "ocpp9.9";

        using var ws = await wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{TEST_CLIENT_ID}"), CancellationToken.None);

        Assert.Null(ws.SubProtocol);
        var result = await ws.ReceiveAsync(new byte[256], CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(WebSocketCloseStatus.ProtocolError, result.CloseStatus);
        Assert.False(string.IsNullOrWhiteSpace(result.CloseStatusDescription));
        Assert.Empty(ingress.Connects);
    }

    [Fact]
    public async Task CloseWithoutASubprotocolWhenTheClientOffersNone()
    {
        var ingress = new FakeChargerIngress();
        using var server = CreateServer(ingress);

        var wsClient = server.CreateWebSocketClient();

        using var ws = await wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{TEST_CLIENT_ID}"), CancellationToken.None);

        Assert.Null(ws.SubProtocol);
        var result = await ws.ReceiveAsync(new byte[256], CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(WebSocketCloseStatus.ProtocolError, result.CloseStatus);
        Assert.False(string.IsNullOrWhiteSpace(result.CloseStatusDescription));
        Assert.Empty(ingress.Connects);
    }

    [Fact]
    public async Task ForwardFrameFromClientToIngress()
    {
        var ingress = new FakeChargerIngress();
        using var server = CreateServer(ingress);

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;

        using var ws = await wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{TEST_CLIENT_ID}"), CancellationToken.None);
        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));

        var frame = Encoding.UTF8.GetBytes("[2,\"req-1\",\"BootNotification\",{}]");
        await ws.SendAsync(frame, WebSocketMessageType.Text, true, CancellationToken.None);

        await TestWebSocket.UntilAsync(() => ingress.Frames.Count == 1, "frame forwarded");

        Assert.Equal(frame, Assert.Single(ingress.Frames).Frame);

        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }
}
