using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Medinilla.Core.Tests;

public class ChargerServiceShould : IDisposable
{
    private static readonly Guid AccountId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly DateTime CreatedAt =
        new(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc);

    private static readonly DateTime ModifiedAt = CreatedAt.AddMinutes(5);

    private readonly TestDbContext _context;
    private readonly Mock<IChargerRouteTable> _routeTable = new();

    public ChargerServiceShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
        _routeTable
            .Setup(r => r.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerRoute?)null);
        _routeTable
            .Setup(r => r.GetManyAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, ChargerRoute>());
    }

    [Fact]
    public async Task ReturnAMaterializedReadModelWithTheReportedConnectorType()
    {
        await SeedCharger("station-1", "CCS2");
        var service = CreateService();

        var charger = await service.GetByClientIdentifier("station-1");

        Assert.Equal("station-1", charger.ClientIdentifier);
        Assert.Equal("Model", charger.Model);
        Assert.Equal(AccountId, charger.AccountId);
        Assert.Equal(RegistrationStatus.Accepted, charger.RegistrationStatus);
        Assert.False(charger.Connected);
        Assert.Null(charger.Protocol);
        Assert.Equal(ConnectorStatus.Faulted, charger.Status);
        Assert.Equal("StationError", charger.ErrorCode);
        Assert.Equal("StationVendorError", charger.VendorErrorCode);
        Assert.Equal("StationVendor", charger.VendorId);
        Assert.Equal("StationInfo", charger.Info);
        Assert.Equal(ModifiedAt, charger.StatusUpdatedAt);
        var connector = Assert.Single(charger.Connectors);
        Assert.Equal(1, connector.EvseId);
        Assert.Equal(ConnectorStatus.Available, connector.ConnectorStatus);
        Assert.Equal("CCS2", connector.ConnectorType);
        Assert.Equal("ConnectorError", connector.ErrorCode);
        Assert.Equal("ConnectorVendorError", connector.VendorErrorCode);
        Assert.Equal("ConnectorVendor", connector.VendorId);
        Assert.Equal("ConnectorInfo", connector.Info);
        Assert.Equal(ModifiedAt, connector.ModifiedAt);
    }

    [Fact]
    public async Task ReportConnectedWhenTheRouteTableHasARoute()
    {
        await SeedCharger("station-1", "CCS2");
        _routeTable
            .Setup(r => r.GetAsync("station-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChargerRoute("reply", "conn-1", OcppProtocols.Ocpp201));
        var service = CreateService();

        var charger = await service.GetByClientIdentifier("station-1");

        Assert.True(charger.Connected);
        Assert.Equal(OcppProtocols.Ocpp201, charger.Protocol);
        Assert.Equal(RegistrationStatus.Accepted, charger.RegistrationStatus);
    }

    [Fact]
    public async Task TranslateAMissingChargerIntoChargerNotFoundException()
    {
        var service = CreateService();

        var exception = await Assert.ThrowsAsync<ChargerNotFoundException>(
            () => service.GetByClientIdentifier("missing-station"));

        Assert.Equal("missing-station", exception.ClientIdentifier);
        Assert.IsType<AggregateRootNotFoundException>(exception.InnerException);
    }

    [Fact]
    public async Task ListChargersAsReadModelsOrderedByClientIdentifier()
    {
        await SeedCharger("station-b", "CCS2");
        await SeedCharger("station-a", "Type2");
        var service = CreateService();

        var chargers = await service.ListPaged(0, 50, AccountId);

        Assert.Equal(["station-a", "station-b"], chargers.Select(c => c.ClientIdentifier));
        Assert.Equal("Type2", Assert.Single(chargers[0].Connectors).ConnectorType);
    }

    [Fact]
    public async Task ListChargersResolvesConnectedStateWithOneBatchLookup()
    {
        await SeedCharger("station-a", "CCS2");
        await SeedCharger("station-b", "CCS2");
        string[]? requested = null;
        _routeTable
            .Setup(r => r.GetManyAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<string>, CancellationToken>((ids, _) => requested = ids.ToArray())
            .ReturnsAsync(new Dictionary<string, ChargerRoute>
            {
                ["station-b"] = new("reply", "conn-1", OcppProtocols.Ocpp201),
            });
        var service = CreateService();

        var chargers = await service.ListPaged(0, 50, AccountId);

        Assert.Equal(["station-a", "station-b"], requested);
        Assert.False(chargers.Single(c => c.ClientIdentifier == "station-a").Connected);
        Assert.Null(chargers.Single(c => c.ClientIdentifier == "station-a").Protocol);
        Assert.True(chargers.Single(c => c.ClientIdentifier == "station-b").Connected);
        Assert.Equal(OcppProtocols.Ocpp201, chargers.Single(c => c.ClientIdentifier == "station-b").Protocol);
        _routeTable.Verify(
            r => r.GetManyAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _routeTable.Verify(
            r => r.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ListOnlyChargersBelongingToTheRequestedAccount()
    {
        var otherAccountId = Guid.NewGuid();
        await SeedCharger("station-a", "CCS2");
        await SeedCharger("station-other", "CCS2", otherAccountId);
        var service = CreateService();

        var chargers = await service.ListPaged(0, 50, otherAccountId);

        Assert.Equal(["station-other"], chargers.Select(c => c.ClientIdentifier));
    }

    public void Dispose() => _context.Dispose();

    private ChargerService CreateService() => new(_context, _routeTable.Object);

    private async Task SeedCharger(string clientIdentifier, string connectorType, Guid? accountId = null)
    {
        var station = new ChargingStation
        {
            Id = Guid.NewGuid(),
            AccountId = accountId ?? AccountId,
            ClientIdentifier = clientIdentifier,
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
            RegistrationStatus = RegistrationStatus.Accepted,
            Alias = "Alias",
            Location = "Location",
            Status = ConnectorStatus.Faulted,
            ErrorCode = "StationError",
            VendorErrorCode = "StationVendorError",
            VendorId = "StationVendor",
            Info = "StationInfo",
            StatusUpdatedAt = ModifiedAt,
            CreatedAt = CreatedAt,
        };
        var connector = new EvseConnector
        {
            EvseId = 1,
            ConnectorId = 1,
            ConnectorStatus = ConnectorStatus.Available,
            ConnectorType = connectorType,
            ErrorCode = "ConnectorError",
            VendorErrorCode = "ConnectorVendorError",
            VendorId = "ConnectorVendor",
            Info = "ConnectorInfo",
            ModifiedAt = ModifiedAt,
        };
        station.EvseConnectors.Add(connector);

        _context.Add(station);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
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
