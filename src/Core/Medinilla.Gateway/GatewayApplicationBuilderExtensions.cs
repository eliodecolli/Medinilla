using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using System.Net;

namespace Medinilla.Gateway;

public static class GatewayApplicationBuilderExtensions
{
    public static IApplicationBuilder UseOcppGatewayForwardedHeaders(this IApplicationBuilder app)
    {
        var options = app.ApplicationServices.GetRequiredService<GatewayOptions>();
        if (options.TrustedProxies.Count == 0)
        {
            return app;
        }

        var forwarded = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        };
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();

        foreach (var value in options.TrustedProxies)
        {
            var proxy = value.Trim();
            if (proxy.Length == 0)
            {
                continue;
            }

            if (IPAddress.TryParse(proxy, out var address))
            {
                forwarded.KnownProxies.Add(address);
            }
            else if (System.Net.IPNetwork.TryParse(proxy, out var network))
            {
                forwarded.KnownIPNetworks.Add(network);
            }
            else
            {
                throw new InvalidOperationException(
                    $"Gateway:TrustedProxies entry '{value}' is not an IP address or network.");
            }
        }

        return app.UseForwardedHeaders(forwarded);
    }
}
