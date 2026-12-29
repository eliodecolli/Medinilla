using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;
using Medinilla.Core.Events;
using Medinilla.Core.Ocpp201.v1.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Ocpp201.Tests;

public class ChargerConfigServiceShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private readonly TestDbContext _context;

    public ChargerConfigServiceShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
    }

    [Fact]
    public async Task StoreTheReportedConnectorTypeOnANewConnector()
    {
        await AddStation();
        var service = CreateService();

        var result = await service.IngestReport(
            ClientIdentifier,
            requestId: 7,
            seqNumber: 0,
            tbc: true,
            data: [CreateConnectorTypeReport("CCS2")]);

        Assert.Equal(ReportNotificationIngestionResult.Ok, result);
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Equal(1, connector.EvseId);
        Assert.Equal(1, connector.ConnectorId);
        Assert.Equal("CCS2", connector.ConnectorType);
    }

    [Fact]
    public async Task UpdateTheReportedConnectorTypeOnAnExistingConnector()
    {
        var station = await AddStation();
        var modifiedAt = new DateTime(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc);
        _context.Add(new EvseConnector
        {
            ChargingStationId = station.Id,
            EvseId = 1,
            ConnectorId = 1,
            ConnectorStatus = ConnectorStatus.Available,
            ModifiedAt = modifiedAt,
        });
        await _context.SaveChangesAsync();
        var service = CreateService();

        var result = await service.IngestReport(
            ClientIdentifier,
            requestId: 7,
            seqNumber: 0,
            tbc: true,
            data: [CreateConnectorTypeReport("Type2")]);

        Assert.Equal(ReportNotificationIngestionResult.Ok, result);
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Equal("Type2", connector.ConnectorType);
        Assert.Equal(ConnectorStatus.Available, connector.ConnectorStatus);
        Assert.Equal(modifiedAt, connector.ModifiedAt);
    }

    private async Task<ChargingStation> AddStation()
    {
        var account = new Account { Id = Guid.NewGuid(), Name = "MedinillaTest-Core" };
        account.Settings = new AccountSettings
        {
            AccountId = account.Id,
            Account = account,
            AllowedMeasurands = string.Empty,
        };
        var station = new ChargingStation
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Account = account,
            ClientIdentifier = ClientIdentifier,
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
        };
        _context.Add(station);
        await _context.SaveChangesAsync();
        return station;
    }

    private ChargerConfigService CreateService() => new(
        NullLogger<ChargerConfigService>.Instance,
        _context,
        new FakeApplicationEventEmitter(),
        new ChargerRegistrationCompletedEventMapper());

    private static ReportData CreateConnectorTypeReport(string connectorType) => new()
    {
        Component = new Component
        {
            Name = "Connector",
            Evse = new EVSE { Id = 1, ConnectorId = 1 },
        },
        Variable = new Variable { Name = "ConnectorType" },
        VariableAttribute =
        [
            new VariableAttribute
            {
                Type = AttributeEnum.Actual,
                Value = connectorType,
                Mutability = MutabilityEnum.ReadOnly,
            },
        ],
    };

    public void Dispose() => _context.Dispose();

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
