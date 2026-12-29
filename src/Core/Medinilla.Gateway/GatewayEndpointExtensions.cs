using Medinilla.Core.Abstractions.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net.WebSockets;

namespace Medinilla.Gateway;

public static class GatewayEndpointExtensions
{
    public static IEndpointConventionBuilder MapOcppWebSocketGateway(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/ws/{clientIdentifier}")
    {
        return endpoints.MapGet(pattern, async (
            string? clientIdentifier,
            HttpContext httpContext,
            GatewayOptions options,
            IChargerAuthenticator authenticator,
            ILogger<ChargerSocket> logger) =>
        {
            if (!httpContext.WebSockets.IsWebSocketRequest)
            {
                await WriteHttpResponse(httpContext, "Only websocket connections are allowed.", StatusCodes.Status400BadRequest);
                return;
            }

            if (string.IsNullOrEmpty(clientIdentifier))
            {
                await WriteHttpResponse(httpContext, "Client Identifier must be provided.", StatusCodes.Status400BadRequest);
                return;
            }

            if (!await authenticator.AuthenticateAsync(clientIdentifier, httpContext, httpContext.RequestAborted))
            {
                await WriteHttpResponse(httpContext, "Unauthorized.", StatusCodes.Status401Unauthorized);
                return;
            }

            var requested = httpContext.WebSockets.WebSocketRequestedProtocols;
            var protocol = options.Protocols.FirstOrDefault(p => requested.Contains(p));

            using var webSocket = await httpContext.WebSockets.AcceptWebSocketAsync(
                new WebSocketAcceptContext
                {
                    DangerousEnableCompression = true,
                    SubProtocol = protocol,
                });

            if (protocol is null)
            {
                await webSocket.CloseOutputAsync(
                    WebSocketCloseStatus.ProtocolError,
                    "No common subprotocol.",
                    CancellationToken.None);
                return;
            }

            logger.LogInformation("Accepting connection from client {ClientId}", clientIdentifier);

            var socket = httpContext.RequestServices.GetRequiredService<ChargerSocket>();
            try
            {
                await socket.Consume(webSocket, clientIdentifier, protocol);
            }
            finally
            {
                await socket.DisposeAsync();
            }

            logger.LogInformation("Dropped connection from {ClientId}", clientIdentifier);
        });
    }

    private static async Task WriteHttpResponse(HttpContext context, string response, int code)
    {
        context.Response.StatusCode = code;
        await context.Response.WriteAsync(response);
    }
}
