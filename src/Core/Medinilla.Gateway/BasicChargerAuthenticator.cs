using Medinilla.Core.Abstractions.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace Medinilla.Gateway;

public sealed class BasicChargerAuthenticator(
    GatewayOptions options,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<BasicChargerAuthenticator> logger) : IChargerAuthenticator
{
    private readonly ChargerAuthenticationRateLimiter _rateLimiter = new(timeProvider);

    public async Task<ChargerAuthenticationResult> AuthenticateAsync(
        string chargerId,
        HttpContext context,
        CancellationToken ct = default)
    {
        if (!context.Request.IsHttps && !options.AllowInsecureTransport)
        {
            return ChargerAuthenticationResult.InsecureTransport;
        }

        if (!TryReadPassword(context.Request, chargerId, out var password))
        {
            return ChargerAuthenticationResult.Rejected;
        }

        var address = RateLimitKey(context.Connection.RemoteIpAddress);
        if (!_rateLimiter.TryBeginAttempt(chargerId, address))
        {
            return ChargerAuthenticationResult.TooManyAttempts;
        }

        var lookup = await LookupAsync(chargerId, refresh: false, ct);
        if (lookup.Status == ChargerCredentialLookupStatus.Unknown)
        {
            _rateLimiter.RecordFailure(address);
            return ChargerAuthenticationResult.Unknown;
        }

        if (lookup.Status == ChargerCredentialLookupStatus.Unavailable)
        {
            _rateLimiter.CancelAttempt(chargerId, address);
            return ChargerAuthenticationResult.Unavailable;
        }

        var record = lookup.Record!;
        if (await TryAuthenticateAsync(chargerId, record, password, address, ct) is { } matched)
        {
            return matched;
        }

        if (_rateLimiter.TryAcquireRefresh(chargerId))
        {
            lookup = await LookupAsync(chargerId, refresh: true, ct);
            if (lookup.Status == ChargerCredentialLookupStatus.Unknown)
            {
                _rateLimiter.RecordFailure(address);
                return ChargerAuthenticationResult.Unknown;
            }

            if (lookup.Status == ChargerCredentialLookupStatus.Unavailable)
            {
                _rateLimiter.CancelAttempt(chargerId, address);
                return ChargerAuthenticationResult.Unavailable;
            }

            record = lookup.Record!;
            if (await TryAuthenticateAsync(chargerId, record, password, address, ct) is { } refreshed)
            {
                return refreshed;
            }
        }

        _rateLimiter.RecordFailure(address);
        return ChargerAuthenticationResult.Rejected;
    }

    private async Task<ChargerAuthenticationResult?> TryAuthenticateAsync(
        string chargerId,
        ChargerCredentialRecord record,
        byte[] password,
        string address,
        CancellationToken ct)
    {
        if (ChargerCredentialHasher.Verify(record, password))
        {
            _rateLimiter.RecordSuccess(chargerId, address);
            return ChargerAuthenticationResult.Allow(record.EffectiveKeyVersion);
        }

        if (ChargerCredentialHasher.VerifyPending(record, password))
        {
            await ReportPendingKeyLoginAsync(chargerId, record.PendingKeyVersion!.Value, ct);
            _rateLimiter.RecordSuccess(chargerId, address);
            return ChargerAuthenticationResult.Allow(record.PendingKeyVersion.Value);
        }

        return null;
    }

    private async Task ReportPendingKeyLoginAsync(
        string chargerId,
        int keyVersion,
        CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reporter = scope.ServiceProvider.GetService<IChargerCredentialLoginReporter>();
            if (reporter is not null)
            {
                await reporter.ReportPendingKeyLoginAsync(chargerId, keyVersion, ct);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Could not report the pending key login for {ChargerId}.",
                chargerId);
        }
    }

    private async Task<ChargerCredentialLookupResult> LookupAsync(
        string chargerId,
        bool refresh,
        CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var source = scope.ServiceProvider.GetRequiredService<IChargerCredentialSource>();
            return await source.GetAsync(chargerId, refresh, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not load the credential for {ChargerId}.", chargerId);
            return ChargerCredentialLookupResult.Unavailable;
        }
    }

    private static bool TryReadPassword(HttpRequest request, string chargerId, out byte[] password)
    {
        password = [];
        if (!request.Headers.TryGetValue(HeaderNames.Authorization, out var values))
        {
            return false;
        }

        if (!AuthenticationHeaderValue.TryParse(values.ToString(), out var header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter))
        {
            return false;
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(header.Parameter);
        }
        catch (FormatException)
        {
            return false;
        }

        var identityPrefix = Encoding.UTF8.GetBytes(chargerId + ":");
        if (decoded.Length < identityPrefix.Length
            || !decoded.AsSpan(0, identityPrefix.Length).SequenceEqual(identityPrefix))
        {
            return false;
        }

        password = decoded[identityPrefix.Length..];
        return true;
    }

    // One IPv6 customer usually holds a whole /64, so single addresses would not limit anything.
    private static string RateLimitKey(IPAddress? address)
    {
        if (address is null)
        {
            return string.Empty;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4().ToString();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return new IPAddress(bytes).ToString();
    }
}
