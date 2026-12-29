using Medinilla.Core.Abstractions.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Text;

namespace Medinilla.Gateway.Tests;

public class BasicChargerAuthenticatorShould
{
    private const string ChargerId = "station-1";
    private static readonly byte[] Password = Encoding.UTF8.GetBytes("0123456789abcdef");
    private static readonly ChargerCredentialRecord ValidRecord =
        ChargerCredentialHasher.Create(Password, version: 3);
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    private static (BasicChargerAuthenticator Authenticator, ServiceProvider Provider) Create(
        FakeChargerCredentialSource source,
        FakeTimeProvider? time = null,
        GatewayOptions? options = null)
    {
        var services = new ServiceCollection();
        services.AddScoped<IChargerCredentialSource>(_ => source);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var authenticator = new BasicChargerAuthenticator(
            options ?? new GatewayOptions(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            time ?? new FakeTimeProvider(Start),
            NullLogger<BasicChargerAuthenticator>.Instance);
        return (authenticator, provider);
    }

    private static DefaultHttpContext Context(
        string? authorization = null,
        bool https = true,
        string remoteAddress = "203.0.113.10")
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = https ? "https" : "http";
        if (authorization is not null)
        {
            context.Request.Headers.Authorization = authorization;
        }
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
        return context;
    }

    private static string BasicHeader(string identity, byte[] password)
    {
        var prefix = Encoding.UTF8.GetBytes(identity + ":");
        var bytes = new byte[prefix.Length + password.Length];
        prefix.CopyTo(bytes, 0);
        password.CopyTo(bytes, prefix.Length);
        return "Basic " + Convert.ToBase64String(bytes);
    }

    private static ChargerCredentialRecord Record(byte[] password, int version = 1, bool revoked = false)
    {
        var record = ChargerCredentialHasher.Create(password, version);
        return revoked ? record with { Revoked = true, Hash = [] } : record;
    }

    [Fact]
    public async Task AllowWhenTheBasicPasswordMatchesAndReturnTheCredentialVersion()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        var result = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password)),
            CancellationToken.None);

        Assert.Equal(ChargerAuthenticationStatus.Allowed, result.Status);
        Assert.Equal(3, result.CredentialVersion);
        var call = Assert.Single(source.Calls);
        Assert.False(call.Refresh);
    }

    [Fact]
    public async Task AcceptAPasswordThatIsNotValidUtf8()
    {
        var binaryPassword = new byte[] { 0xFF, 0xFE, 0x80, 0x00, 0x01, 0x02 };
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(Record(binaryPassword)),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        var result = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, binaryPassword)),
            CancellationToken.None);

        Assert.True(result.IsAllowed);
    }

    [Fact]
    public async Task RejectAMissingMalformedOrWrongIdentityHeaderWithoutLookingUp()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        string?[] headers =
        [
            null,
            "Basic",
            "Basic not-base64!!",
            "Bearer abc",
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("no-colon")),
            BasicHeader("other-station", Password),
        ];

        foreach (var header in headers)
        {
            var result = await authenticator.AuthenticateAsync(
                ChargerId,
                Context(header),
                CancellationToken.None);

            Assert.Equal(ChargerAuthenticationStatus.Rejected, result.Status);
        }

        Assert.Empty(source.Calls);
    }

    [Fact]
    public async Task AskOnceMoreWithRefreshWhenThePasswordDoesNotMatchTheRecord()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        var result = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"))),
            CancellationToken.None);

        Assert.Equal(ChargerAuthenticationStatus.Rejected, result.Status);
        Assert.Equal(2, source.Calls.Count);
        Assert.False(source.Calls[0].Refresh);
        Assert.True(source.Calls[1].Refresh);
    }

    [Fact]
    public async Task AcceptTheNewPasswordWhenTheRefreshedRecordMatches()
    {
        var newPassword = Encoding.UTF8.GetBytes("fedcba9876543210");
        var oldRecord = Record(Password, version: 1);
        var newRecord = Record(newPassword, version: 2);
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, refresh) => ChargerCredentialLookupResult.Found(refresh ? newRecord : oldRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        var result = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, newPassword)),
            CancellationToken.None);

        Assert.Equal(ChargerAuthenticationStatus.Allowed, result.Status);
        Assert.Equal(2, result.CredentialVersion);
        Assert.Equal([false, true], source.Calls.Select(call => call.Refresh));
    }

    [Fact]
    public async Task ReturnUnknownWithoutRefreshing()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Unknown,
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        var result = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password)),
            CancellationToken.None);

        Assert.Equal(ChargerAuthenticationStatus.Unknown, result.Status);
        var call = Assert.Single(source.Calls);
        Assert.False(call.Refresh);
    }

    [Fact]
    public async Task ReturnUnavailableWhenTheSourceIsUnavailable()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Unavailable,
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        var result = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password)),
            CancellationToken.None);

        Assert.Equal(ChargerAuthenticationStatus.Unavailable, result.Status);
        Assert.Single(source.Calls);
    }

    [Fact]
    public async Task RefusePlainHttpBeforeReadingThePasswordUnlessInsecureTransportIsAllowed()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (strict, strictProvider) = Create(source);
        using var _ = strictProvider;
        var (insecureAllowed, insecureProvider) = Create(
            source,
            options: new GatewayOptions { AllowInsecureTransport = true });
        using var __ = insecureProvider;

        var refused = await strict.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password), https: false),
            CancellationToken.None);
        Assert.Equal(ChargerAuthenticationStatus.InsecureTransport, refused.Status);
        Assert.Empty(source.Calls);

        var allowed = await insecureAllowed.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password), https: false),
            CancellationToken.None);
        Assert.True(allowed.IsAllowed);
    }

    [Fact]
    public async Task LimitAttemptsPerIdentityAndAddressUntilTheWindowExpires()
    {
        var time = new FakeTimeProvider(Start);
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source, time);
        using var _ = provider;

        for (var i = 0; i < ChargerAuthenticationRateLimiter.PairLimit; i++)
        {
            var rejected = await authenticator.AuthenticateAsync(
                ChargerId,
                Context(BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"))),
                CancellationToken.None);
            Assert.Equal(ChargerAuthenticationStatus.Rejected, rejected.Status);
        }

        var callsBeforeBlocked = source.Calls.Count;
        var blocked = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password)),
            CancellationToken.None);
        Assert.Equal(ChargerAuthenticationStatus.TooManyAttempts, blocked.Status);
        Assert.Equal(callsBeforeBlocked, source.Calls.Count);

        time.UtcNow += ChargerAuthenticationRateLimiter.AttemptWindow;
        var allowed = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password)),
            CancellationToken.None);
        Assert.True(allowed.IsAllowed);
    }

    [Fact]
    public async Task CheckNoMorePasswordsThanTheLimitWhenAttemptsRunInParallel()
    {
        var source = new GatedCredentialSource();
        var services = new ServiceCollection();
        services.AddScoped<IChargerCredentialSource>(_ => source);
        using var provider = services.BuildServiceProvider();
        var authenticator = new BasicChargerAuthenticator(
            new GatewayOptions(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FakeTimeProvider(Start),
            NullLogger<BasicChargerAuthenticator>.Instance);
        var wrong = BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"));

        var attempts = Enumerable.Range(0, 20)
            .Select(_ => authenticator.AuthenticateAsync(ChargerId, Context(wrong), CancellationToken.None))
            .ToList();
        source.Gate.SetResult(ChargerCredentialLookupResult.Found(ValidRecord));
        var results = await Task.WhenAll(attempts);

        Assert.Equal(
            ChargerAuthenticationRateLimiter.PairLimit,
            results.Count(result => result.Status == ChargerAuthenticationStatus.Rejected));
        Assert.Equal(
            20 - ChargerAuthenticationRateLimiter.PairLimit,
            results.Count(result => result.Status == ChargerAuthenticationStatus.TooManyAttempts));
    }

    [Fact]
    public async Task NotCountAttemptsWhileTheSourceIsUnavailable()
    {
        var source = new FakeChargerCredentialSource();
        var (authenticator, provider) = Create(source);
        using var _ = provider;
        var header = BasicHeader(ChargerId, Password);

        for (var i = 0; i <= ChargerAuthenticationRateLimiter.PairLimit; i++)
        {
            var result = await authenticator.AuthenticateAsync(ChargerId, Context(header), CancellationToken.None);
            Assert.Equal(ChargerAuthenticationStatus.Unavailable, result.Status);
        }
    }

    [Fact]
    public async Task LimitAnIpv6NetworkAsOneAddress()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;
        var wrong = BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"));

        for (var i = 0; i < ChargerAuthenticationRateLimiter.PairLimit; i++)
        {
            await authenticator.AuthenticateAsync(
                ChargerId, Context(wrong, remoteAddress: $"2001:db8::{i + 1}"), CancellationToken.None);
        }

        var sameNetwork = await authenticator.AuthenticateAsync(
            ChargerId, Context(wrong, remoteAddress: "2001:db8::ffff"), CancellationToken.None);
        var otherNetwork = await authenticator.AuthenticateAsync(
            ChargerId, Context(wrong, remoteAddress: "2001:db8:0:1::1"), CancellationToken.None);

        Assert.Equal(ChargerAuthenticationStatus.TooManyAttempts, sameNetwork.Status);
        Assert.Equal(ChargerAuthenticationStatus.Rejected, otherNetwork.Status);
    }

    private sealed class GatedCredentialSource : IChargerCredentialSource
    {
        public TaskCompletionSource<ChargerCredentialLookupResult> Gate { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ChargerCredentialLookupResult> GetAsync(
            string chargerId,
            bool refresh,
            CancellationToken ct = default) => Gate.Task;
    }

    [Fact]
    public async Task ClearThePairLimitOnSuccess()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;
        var wrong = BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"));

        for (var i = 0; i < ChargerAuthenticationRateLimiter.PairLimit - 1; i++)
        {
            var rejected = await authenticator.AuthenticateAsync(ChargerId, Context(wrong), CancellationToken.None);
            Assert.Equal(ChargerAuthenticationStatus.Rejected, rejected.Status);
        }

        var allowed = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password)),
            CancellationToken.None);
        Assert.True(allowed.IsAllowed);

        for (var i = 0; i < ChargerAuthenticationRateLimiter.PairLimit; i++)
        {
            var rejected = await authenticator.AuthenticateAsync(ChargerId, Context(wrong), CancellationToken.None);
            Assert.Equal(ChargerAuthenticationStatus.Rejected, rejected.Status);
        }
    }

    [Fact]
    public async Task NeverLockOutTheSameIdentityFromAnotherAddress()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;
        var wrong = BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"));

        for (var i = 0; i < ChargerAuthenticationRateLimiter.PairLimit; i++)
        {
            await authenticator.AuthenticateAsync(
                ChargerId,
                Context(wrong, remoteAddress: "203.0.113.10"),
                CancellationToken.None);
        }

        var blocked = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password), remoteAddress: "203.0.113.10"),
            CancellationToken.None);
        Assert.Equal(ChargerAuthenticationStatus.TooManyAttempts, blocked.Status);

        var allowed = await authenticator.AuthenticateAsync(
            ChargerId,
            Context(BasicHeader(ChargerId, Password), remoteAddress: "203.0.113.11"),
            CancellationToken.None);
        Assert.True(allowed.IsAllowed);
    }

    [Fact]
    public async Task LimitAllIdentitiesTogetherPerAddressWithoutBlockingAnotherAddress()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Unknown,
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;

        for (var i = 0; i < ChargerAuthenticationRateLimiter.AddressLimit; i++)
        {
            var result = await authenticator.AuthenticateAsync(
                $"charger-{i}",
                Context(BasicHeader($"charger-{i}", Password), remoteAddress: "203.0.113.10"),
                CancellationToken.None);
            Assert.Equal(ChargerAuthenticationStatus.Unknown, result.Status);
        }

        var callsBeforeBlocked = source.Calls.Count;
        var blocked = await authenticator.AuthenticateAsync(
            "fresh-charger",
            Context(BasicHeader("fresh-charger", Password), remoteAddress: "203.0.113.10"),
            CancellationToken.None);
        Assert.Equal(ChargerAuthenticationStatus.TooManyAttempts, blocked.Status);
        Assert.Equal(callsBeforeBlocked, source.Calls.Count);

        var otherAddress = await authenticator.AuthenticateAsync(
            "fresh-charger",
            Context(BasicHeader("fresh-charger", Password), remoteAddress: "203.0.113.11"),
            CancellationToken.None);
        Assert.Equal(ChargerAuthenticationStatus.Unknown, otherAddress.Status);
    }

    [Fact]
    public async Task LimitRefreshesPerCharger()
    {
        var source = new FakeChargerCredentialSource
        {
            Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
        };
        var (authenticator, provider) = Create(source);
        using var _ = provider;
        var wrong = BasicHeader(ChargerId, Encoding.UTF8.GetBytes("wrong-password-123"));

        for (var i = 0; i <= ChargerAuthenticationRateLimiter.RefreshLimit; i++)
        {
            var result = await authenticator.AuthenticateAsync(
                ChargerId,
                Context(wrong, remoteAddress: $"198.51.100.{i + 1}"),
                CancellationToken.None);
            Assert.Equal(ChargerAuthenticationStatus.Rejected, result.Status);
        }

        Assert.Equal(
            ChargerAuthenticationRateLimiter.RefreshLimit,
            source.Calls.Count(call => call.Refresh));
        Assert.Equal(ChargerAuthenticationRateLimiter.RefreshLimit + 1, source.Calls.Count(call => !call.Refresh));
    }

    [Fact]
    public async Task ResolveTheCredentialSourceFromAFreshScopeForEachLookup()
    {
        var created = 0;
        var services = new ServiceCollection();
        services.AddScoped<IChargerCredentialSource>(_ =>
        {
            Interlocked.Increment(ref created);
            return new FakeChargerCredentialSource
            {
                Handler = (_, _) => ChargerCredentialLookupResult.Found(ValidRecord),
            };
        });
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var authenticator = new BasicChargerAuthenticator(
            new GatewayOptions(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FakeTimeProvider(Start),
            NullLogger<BasicChargerAuthenticator>.Instance);
        var context = Context(BasicHeader(ChargerId, Password));

        await authenticator.AuthenticateAsync(ChargerId, context, CancellationToken.None);
        Assert.Equal(1, created);

        await authenticator.AuthenticateAsync(ChargerId, context, CancellationToken.None);
        Assert.Equal(2, created);
    }
}
