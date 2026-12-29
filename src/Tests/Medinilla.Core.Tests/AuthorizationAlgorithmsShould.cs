using System.Text.Json;
using Medinilla.Core.Authorization;
using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;

namespace Medinilla.Core.Tests;

public class AuthorizationAlgorithmsShould
{
    [Theory]
    [InlineData("LOC-001", TokenAuthorizationStatus.NotAtThisLocation)]
    [InlineData("LOC-002", TokenAuthorizationStatus.Accepted)]
    public async Task ApplyLocationCheckFromCamelCaseBlob(string locationName, TokenAuthorizationStatus expected)
    {
        var context = CreateContext(
            """{"locationCheck":{"blockedLocations":["LOC-001"]}}""",
            locationName: locationName);

        var status = await new LocationCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData(1, TokenAuthorizationStatus.Accepted)]
    [InlineData(2, TokenAuthorizationStatus.NotAllowedTypeEVSE)]
    [InlineData(3, TokenAuthorizationStatus.NotAllowedTypeEVSE)]
    public async Task ApplyEvseCheckFromCamelCaseBlob(int evseId, TokenAuthorizationStatus expected)
    {
        var context = CreateContext(
            """{"evseCheck":{"evses":[{"evseId":1,"allowed":true},{"evseId":2,"allowed":false}]}}""",
            evseId: evseId);

        var status = await new EvseCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData("2000-01-01T00:00:00Z", "2100-01-01T00:00:00Z", TokenAuthorizationStatus.Accepted)]
    [InlineData("2000-01-01T00:00:00Z", "2001-01-01T00:00:00Z", TokenAuthorizationStatus.NotAtThisTime)]
    public async Task ApplyDateRangeCheckFromCamelCaseBlob(
        string start,
        string end,
        TokenAuthorizationStatus expected)
    {
        var context = CreateContext(
            "{\"dateRangeCheck\":{\"start\":\"" + start + "\",\"end\":\"" + end + "\"}}");

        var status = await new DateRangeCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData(5, 3, TokenAuthorizationStatus.Accepted)]
    [InlineData(5, 10, TokenAuthorizationStatus.NoCredit)]
    public async Task ApplyCreditCheckFromCamelCaseBlob(
        decimal activeCredit,
        decimal requiredCredit,
        TokenAuthorizationStatus expected)
    {
        var context = CreateContext("""{"creditCheck":{"flag":true}}""");
        context.IdToken = new DbIdToken
        {
            User = new AuthorizationUser { ActiveCredit = activeCredit },
        };
        context.UserActiveCredit = requiredCredit;

        var status = await new CreditCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData(false, TokenAuthorizationStatus.Accepted)]
    [InlineData(true, TokenAuthorizationStatus.Expired)]
    public async Task ApplyExpiryCheck(bool expired, TokenAuthorizationStatus expected)
    {
        var context = CreateContext("""{"expiryCheck":{"flag":true}}""");
        context.IdToken = new DbIdToken
        {
            ExpiryDate = DateTime.UtcNow.AddHours(expired ? -1 : 1),
        };

        var status = await new ExpiryCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Fact]
    public async Task AcceptAValidTokenForANewlyRegisteredStationUsingDefaultRules()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        context.Add(new Account { Id = Guid.NewGuid(), Name = "MedinillaTest-Core" });
        await context.SaveChangesAsync();

        var booting = new ChargingStationBooting(
            context,
            new FakeApplicationEventEmitter(),
            new BootupEventMapper(),
            new MedinillaCoreOptions { AutoRegisterAccountName = "MedinillaTest-Core" },
            NullLogger<ChargingStationBooting>.Instance);
        await booting.ProcessBootup(
            "station-1",
            new ChargerBoot("PowerUp", "Vendor", "Model"));

        var service = new AuthorizationService(
            context,
            NullLogger<AuthorizationService>.Instance,
            new AuthorizationAlgorithmFactory(
                [
                    new DefaultAuthorization(),
                    new ExpiryCheckAlgo(),
                    new EvseCheckAlgo(),
                    new LocationCheckAlgo(),
                    new DateRangeCheckAlgo(),
                    new CreditCheckAlgo(),
                ],
                NullLogger<AuthorizationAlgorithmFactory>.Instance));
        var token = CentralConfig.GetMedinillaConfiguration().DefaultUser.Token;

        var outcome = await service.ProcessAuthorization("station-1", token);

        Assert.Equal(AuthorizationProcessingStatus.Completed, outcome.Status);
        Assert.Equal(TokenAuthorizationStatus.Accepted, outcome.TokenStatus);
    }

    private static AuthorizationContext CreateContext(
        string authBlob,
        string? locationName = null,
        int? evseId = null) => new()
    {
        AuthorizationDetails = new AuthorizationDetails
        {
            AuthBlob = JsonDocument.Parse(authBlob),
        },
        LocationName = locationName,
        EvseId = evseId,
    };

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
