using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Security;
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

public class AuthenticationEndpointShould
{
    private const string ChargerId = "station-1";
    private static readonly byte[] Password = Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly ChargerCredentialRecord ValidRecord =
        ChargerCredentialHasher.Create(Password, version: 1);

    private sealed class StubAuthenticator(ChargerAuthenticationResult result) : IChargerAuthenticator
    {
        public Task<ChargerAuthenticationResult> AuthenticateAsync(
            string chargerId,
            HttpContext context,
            CancellationToken ct = default) => Task.FromResult(result);
    }

    private sealed class ResponseCapture
    {
        public int StatusCode { get; set; }
        public string WwwAuthenticate { get; set; } = string.Empty;
    }

    private static TestServer CreateServer(
        FakeChargerIngress ingress,
        FakeChargerCredentialSource? source = null,
        IChargerAuthenticator? authenticator = null,
        Action<GatewayOptions>? configure = null,
        string remoteAddress = "203.0.113.1",
        ResponseCapture? capture = null)
    {
        var builder = new WebHostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddRouting();
                services.AddSingleton<IChargerIngress>(ingress);
                services.AddTransient<IOcppMessageQueue>(_ => new FakeMessageQueue());
                if (source is not null)
                {
                    services.AddScoped<IChargerCredentialSource>(_ => source);
                }
                if (authenticator is not null)
                {
                    services.AddSingleton(authenticator);
                }
                services.AddOcppWebSocketGateway(options =>
                {
                    if (configure is null)
                    {
                        options.AllowInsecureTransport = true;
                    }
                    else
                    {
                        configure(options);
                    }
                });
            })
            .Configure(app =>
            {
                app.Use(async (context, next) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
                    await next();
                });
                app.UseOcppGatewayForwardedHeaders();
                if (capture is not null)
                {
                    app.Use((context, next) =>
                    {
                        context.Response.OnStarting(() =>
                        {
                            capture.StatusCode = context.Response.StatusCode;
                            capture.WwwAuthenticate = context.Response.Headers.WWWAuthenticate.ToString();
                            return Task.CompletedTask;
                        });
                        return next();
                    });
                }
                app.UseRouting();
                app.UseWebSockets();
                app.UseEndpoints(endpoints => endpoints.MapOcppWebSocketGateway());
            });

        return new TestServer(builder);
    }

    private static string BasicHeader(string identity, byte[] password)
    {
        var prefix = Encoding.UTF8.GetBytes(identity + ":");
        var bytes = new byte[prefix.Length + password.Length];
        prefix.CopyTo(bytes, 0);
        password.CopyTo(bytes, prefix.Length);
        return "Basic " + Convert.ToBase64String(bytes);
    }

    [Theory]
    [InlineData(ChargerAuthenticationStatus.Unknown, HttpStatusCode.NotFound)]
    [InlineData(ChargerAuthenticationStatus.Rejected, HttpStatusCode.Unauthorized)]
    [InlineData(ChargerAuthenticationStatus.InsecureTransport, HttpStatusCode.Forbidden)]
    [InlineData(ChargerAuthenticationStatus.TooManyAttempts, HttpStatusCode.TooManyRequests)]
    [InlineData(ChargerAuthenticationStatus.Unavailable, HttpStatusCode.ServiceUnavailable)]
    public async Task MapAuthenticationOutcomesToStatusCodes(
        ChargerAuthenticationStatus status,
        HttpStatusCode expected)
    {
        var capture = new ResponseCapture();
        using var server = CreateServer(
            new FakeChargerIngress(),
            authenticator: new StubAuthenticator(new ChargerAuthenticationResult(status)),
            capture: capture);
        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{ChargerId}"),
            CancellationToken.None));

        Assert.Contains(((int)expected).ToString(), ex.Message);
        Assert.Equal((int)expected, capture.StatusCode);
        if (status == ChargerAuthenticationStatus.Rejected)
        {
            Assert.Equal("Basic realm=\"ocpp\"", capture.WwwAuthenticate);
        }
        else
        {
            Assert.Empty(capture.WwwAuthenticate);
        }
    }

    [Fact]
    public async Task AcceptABasicAuthenticatedConnection()
    {
        var ingress = new FakeChargerIngress();
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        using var server = CreateServer(ingress, source);

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;
            request.Headers.Authorization = BasicHeader(ChargerId, Password);
        };

        using var ws = await wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{ChargerId}"),
            CancellationToken.None);

        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(ingress.Connects);

        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [Fact]
    public async Task RejectAWrongPasswordWithBasicChallenge()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var capture = new ResponseCapture();
        using var server = CreateServer(new FakeChargerIngress(), source, capture: capture);
        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;
            request.Headers.Authorization = BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"));
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{ChargerId}"),
            CancellationToken.None));

        Assert.Contains("401", ex.Message);
        Assert.Equal((int)HttpStatusCode.Unauthorized, capture.StatusCode);
        Assert.Equal("Basic realm=\"ocpp\"", capture.WwwAuthenticate);
    }

    [Fact]
    public async Task IgnoreForwardedHeadersWhenNoTrustedProxiesAreConfigured()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        using var server = CreateServer(
            new FakeChargerIngress(),
            source,
            configure: _ => { },
            remoteAddress: "10.0.0.5");

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;
            request.Headers.Authorization = BasicHeader(ChargerId, Password);
            request.Headers["X-Forwarded-Proto"] = "https";
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{ChargerId}"),
            CancellationToken.None));
        Assert.Contains("403", ex.Message);
    }

    [Fact]
    public async Task TrustForwardedHeadersFromAConfiguredProxyNetwork()
    {
        var ingress = new FakeChargerIngress();
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        using var server = CreateServer(
            ingress,
            source,
            configure: options => options.TrustedProxies = ["10.0.0.0/8"],
            remoteAddress: "10.0.0.5");

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;
            request.Headers.Authorization = BasicHeader(ChargerId, Password);
            request.Headers["X-Forwarded-Proto"] = "https";
            request.Headers["X-Forwarded-For"] = "203.0.113.50";
        };

        using var ws = await wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{ChargerId}"),
            CancellationToken.None);

        await ingress.Connected.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(ingress.Connects);

        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [Fact]
    public async Task IgnoreForwardedHeadersFromAnUntrustedRemoteAddress()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        using var server = CreateServer(
            new FakeChargerIngress(),
            source,
            configure: options => options.TrustedProxies = ["10.0.0.1"],
            remoteAddress: "10.0.0.2");

        var wsClient = server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            request.Headers["Sec-WebSocket-Protocol"] = OcppProtocols.Ocpp201;
            request.Headers.Authorization = BasicHeader(ChargerId, Password);
            request.Headers["X-Forwarded-Proto"] = "https";
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => wsClient.ConnectAsync(
            new Uri(server.BaseAddress, $"/ws/{ChargerId}"),
            CancellationToken.None));
        Assert.Contains("403", ex.Message);
    }
}
