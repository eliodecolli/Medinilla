using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.v1.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using DbChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Ocpp201.Tests;

public class RouterServicesShould
{
    private static MedinillaOcppDbContext CreateContext() => new TestDbContext(
        new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static RouterServices CreateService(MedinillaOcppDbContext context) =>
        new(NullLogger<RouterServices>.Instance, context);

    [Fact]
    public async Task AcceptAnAcceptedCharger()
    {
        await using var context = CreateContext();
        context.Add(new DbChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = "station-1",
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
            RegistrationStatus = RegistrationStatus.Accepted,
        });
        await context.SaveChangesAsync();

        Assert.True(await CreateService(context).ValidateChargingStationAvailability("station-1"));
    }

    [Fact]
    public async Task RefuseAPendingCharger()
    {
        await using var context = CreateContext();
        context.Add(new DbChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = "station-1",
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
            RegistrationStatus = RegistrationStatus.Pending,
        });
        await context.SaveChangesAsync();

        Assert.False(await CreateService(context).ValidateChargingStationAvailability("station-1"));
    }

    [Fact]
    public async Task RefuseAnUnknownCharger()
    {
        await using var context = CreateContext();

        Assert.False(await CreateService(context).ValidateChargingStationAvailability("missing-station"));
    }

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
