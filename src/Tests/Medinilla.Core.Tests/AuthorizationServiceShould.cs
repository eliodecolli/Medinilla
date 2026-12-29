using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using DbIdTokenType = Medinilla.Core.DataAccess.Relational.Enums.IdTokenType;

namespace Medinilla.Core.Tests;

public class AuthorizationServiceShould : IDisposable
{
    private readonly TestDbContext _context;
    private readonly Mock<IAuthAlgorithm> _algorithm = new(MockBehavior.Strict);

    public AuthorizationServiceShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
        _algorithm.SetupGet(a => a.Algorithm).Returns(AuthorizationAlgorithm.Default);
        _algorithm.SetupGet(a => a.Priority).Returns(0);
        _algorithm.Setup(a => a.Authorize(It.IsAny<AuthorizationContext>()))
            .ReturnsAsync(TokenAuthorizationStatus.Accepted);
    }

    [Fact]
    public async Task ResolveAKnownTokenAndPreserveThePipelineOutcome()
    {
        var expiry = new DateTime(2030, 1, 2, 15, 0, 0, DateTimeKind.Utc);
        var station = await AddStation();
        station.IdTokens.Add(new DbIdToken
        {
            Token = "token-1",
            IdType = DbIdTokenType.ISO14443,
            ExpiryDate = expiry,
        });
        await _context.SaveChangesAsync();

        var outcome = await CreateService().ProcessAuthorization("station-1", "token-1");

        Assert.Equal(AuthorizationProcessingStatus.Completed, outcome.Status);
        Assert.Equal(TokenAuthorizationStatus.Accepted, outcome.TokenStatus);
        Assert.Equal(expiry, outcome.CacheExpiryDateTime);
        _algorithm.Verify(a => a.Authorize(It.IsAny<AuthorizationContext>()), Times.Once);
    }

    [Fact]
    public async Task MatchAKnownTokenCaseInsensitively()
    {
        var station = await AddStation();
        station.IdTokens.Add(new DbIdToken
        {
            Token = "DEADBEEF",
            IdType = DbIdTokenType.ISO14443,
        });
        await _context.SaveChangesAsync();

        var outcome = await CreateService().ProcessAuthorization("station-1", "deadbeef");

        Assert.Equal(AuthorizationProcessingStatus.Completed, outcome.Status);
        Assert.Equal(TokenAuthorizationStatus.Accepted, outcome.TokenStatus);
        _algorithm.Verify(a => a.Authorize(It.Is<AuthorizationContext>(c =>
            c.IdToken != null && c.IdToken.Token == "DEADBEEF")), Times.Once);
    }

    [Fact]
    public async Task OmitCacheExpiryWhenTheTokenHasNone()
    {
        var station = await AddStation();
        station.IdTokens.Add(new DbIdToken { Token = "token-1", IdType = DbIdTokenType.ISO14443 });
        await _context.SaveChangesAsync();

        var outcome = await CreateService().ProcessAuthorization("station-1", "token-1");

        Assert.Equal(AuthorizationProcessingStatus.Completed, outcome.Status);
        Assert.Null(outcome.CacheExpiryDateTime);
    }

    [Fact]
    public async Task ReportUnknownForASuppliedTokenThatIsNotRegistered()
    {
        await AddStation();

        var outcome = await CreateService().ProcessAuthorization("station-1", "unknown-token");

        Assert.Equal(AuthorizationProcessingStatus.Completed, outcome.Status);
        Assert.Equal(TokenAuthorizationStatus.Unknown, outcome.TokenStatus);
        _algorithm.Verify(a => a.Authorize(It.IsAny<AuthorizationContext>()), Times.Never);
    }

    [Fact]
    public async Task SurfaceKnownAuthorizationFailuresAsTypedOutcomes()
    {
        await AddStation();
        _algorithm.Setup(a => a.Authorize(It.IsAny<AuthorizationContext>()))
            .ThrowsAsync(new OcppAuthorizationException("authorization failed"));

        var outcome = await CreateService().ProcessAuthorization("station-1", null);

        Assert.Equal(AuthorizationProcessingStatus.AuthorizationError, outcome.Status);
        Assert.Equal("authorization failed", outcome.ErrorMessage);
    }

    [Fact]
    public async Task ReportAMissingChargingStationAsATypedOutcome()
    {
        var outcome = await CreateService().ProcessAuthorization("unknown-station", null);

        Assert.Equal(AuthorizationProcessingStatus.ChargingStationNotFound, outcome.Status);
    }

    public void Dispose() => _context.Dispose();

    private AuthorizationService CreateService() => new(
        _context,
        NullLogger<AuthorizationService>.Instance,
        new AuthorizationAlgorithmFactory(
            [_algorithm.Object],
            NullLogger<AuthorizationAlgorithmFactory>.Instance));

    private async Task<ChargingStation> AddStation()
    {
        var station = new ChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = "station-1",
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
        };
        _context.Add(station);
        await _context.SaveChangesAsync();
        return station;
    }

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }
}
