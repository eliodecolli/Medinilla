using System.Text.Json;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;
using Medinilla.Core.Ocpp201.Events;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.Logic.Authorization;
using Medinilla.Core.Ocpp201.Logic.Authorization.Algorithms;
using Medinilla.Core.Ocpp201.Logic.Configuration;
using Medinilla.Core.Ocpp201.v1.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using OcppChargingStation = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.ChargingStation;
using OcppIdToken = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.IdToken;
using OcppIdTokenType = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.IdTokenType;

namespace Medinilla.Core.Ocpp201.Tests;

public class AuthorizationAlgorithmsShould
{
    [Theory]
    [InlineData("LOC-001", AuthorizeStatus.NotAtThisLocation)]
    [InlineData("LOC-002", AuthorizeStatus.Accepted)]
    public async Task ApplyLocationCheckFromCamelCaseBlob(string locationName, string expected)
    {
        var context = CreateContext(
            """{"locationCheck":{"blockedLocations":["LOC-001"]}}""",
            locationName: locationName);

        var status = await new LocationCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData(1, AuthorizeStatus.Accepted)]
    [InlineData(2, AuthorizeStatus.NotAllowedTypeEVSE)]
    [InlineData(3, AuthorizeStatus.NotAllowedTypeEVSE)]
    public async Task ApplyEvseCheckFromCamelCaseBlob(int evseId, string expected)
    {
        var context = CreateContext(
            """{"evseCheck":{"evses":[{"evseId":1,"allowed":true},{"evseId":2,"allowed":false}]}}""",
            evseId: evseId);

        var status = await new EvseCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData("2000-01-01T00:00:00Z", "2100-01-01T00:00:00Z", AuthorizeStatus.Accepted)]
    [InlineData("2000-01-01T00:00:00Z", "2001-01-01T00:00:00Z", AuthorizeStatus.NotAtThisTime)]
    public async Task ApplyDateRangeCheckFromCamelCaseBlob(string start, string end, string expected)
    {
        var context = CreateContext(
            "{\"dateRangeCheck\":{\"start\":\"" + start + "\",\"end\":\"" + end + "\"}}");

        var status = await new DateRangeCheckAlgo().Authorize(context);

        Assert.Equal(expected, status);
    }

    [Theory]
    [InlineData(5, 3, AuthorizeStatus.Accepted)]
    [InlineData(5, 10, AuthorizeStatus.NoCredit)]
    public async Task ApplyCreditCheckFromCamelCaseBlob(decimal activeCredit, decimal requiredCredit, string expected)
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
    [InlineData(false, AuthorizeStatus.Accepted)]
    [InlineData(true, AuthorizeStatus.Expired)]
    public async Task ApplyExpiryCheck(bool expired, string expected)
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
            NullLogger<ChargingStationBooting>.Instance);
        await booting.ProcessBootup(
            "station-1",
            new BootNotificationRequest(
                BootReasonEnum.PowerUp,
                new OcppChargingStation { Model = "Model", VendorName = "Vendor" }));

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

        var outcome = await service.ProcessAuthorization(
            "station-1",
            new AuthorizeRequest
            {
                IdToken = new OcppIdToken { Token = token, Type = OcppIdTokenType.ISO14443 },
            });

        Assert.Equal(AuthorizationProcessingStatus.Completed, outcome.Status);
        Assert.Equal(AuthorizeStatus.Accepted, outcome.Response!.IdTokenInfo.Status);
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
        : MedinillaOcppDbContext(options, [new Ocpp201EntityModelContributor()])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }
}
