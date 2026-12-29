using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using DbChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Tests;

public class StatusNotificationServiceShould : IDisposable
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 14, 10, 30, 0, TimeSpan.Zero);

    private static readonly DateTime ReportedAt = Now.UtcDateTime;

    private static readonly Guid AccountId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly TestDbContext _context;
    private readonly FakeApplicationEventEmitter _emitter = new();
    private readonly FakeTimeProvider _timeProvider = new(Now);

    public StatusNotificationServiceShould()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestDbContext(options);
        _context.Add(new DbChargingStation
        {
            Id = Guid.NewGuid(),
            AccountId = AccountId,
            ClientIdentifier = "station-1",
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
        });
        _context.SaveChanges();
    }

    [Fact]
    public async Task EmitEveryCommittedStatusNotification()
    {
        var service = CreateService();
        var request = CreateRequest();

        await service.ProcessNotification("station-1", request);
        await service.ProcessNotification("station-1", request);

        Assert.Equal(2, _emitter.Events.Count);
        Assert.All(_emitter.Events, emitted =>
        {
            Assert.Equal(WebhookEventTypes.ConnectorStatus, emitted.EventType);
            var payload = Assert.IsType<StatusNotificationEvent>(emitted.Payload);
            Assert.Equal("station-1", payload.ChargerId);
            Assert.Equal(AccountId.ToString("D"), payload.AccountId);
            Assert.Equal(2, payload.EvseId);
            Assert.Equal(1, payload.ConnectorId);
            Assert.Equal("Available", payload.ConnectorStatus);
            Assert.Equal(ReportedAt, payload.Timestamp.ToDateTime());
        });
        Assert.Single(_context.Set<EvseConnector>());
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(0, 1)]
    public async Task UpdateTheStationForConnectorOrEvseZeroWithoutCreatingAConnector(
        int? evseId,
        int connectorId)
    {
        var service = CreateService();
        var request = new ConnectorStatusReport(
            EvseId: evseId,
            ConnectorId: connectorId,
            Status: ConnectorStatus.Faulted,
            Timestamp: ReportedAt,
            ErrorCode: "E1",
            VendorErrorCode: "V1",
            VendorId: "vendor",
            Info: "info");

        await service.ProcessNotification("station-1", request);
        await service.ProcessNotification(
            "station-1",
            request with { Status = ConnectorStatus.Available, Timestamp = ReportedAt.AddMinutes(-1) });

        _context.ChangeTracker.Clear();
        var station = await _context.Set<DbChargingStation>().SingleAsync();
        Assert.Equal(ConnectorStatus.Faulted, station.Status);
        Assert.Equal("E1", station.ErrorCode);
        Assert.Equal("V1", station.VendorErrorCode);
        Assert.Equal("vendor", station.VendorId);
        Assert.Equal("info", station.Info);
        Assert.Equal(ReportedAt, station.StatusUpdatedAt);
        Assert.Empty(await _context.Set<EvseConnector>().ToListAsync());
        var emitted = Assert.Single(_emitter.Events);
        var payload = Assert.IsType<StatusNotificationEvent>(emitted.Payload);
        Assert.Equal(0, payload.ConnectorId);
        Assert.False(payload.HasEvseId);
        Assert.Equal("Faulted", payload.ConnectorStatus);
        Assert.Equal("E1", payload.ErrorCode);
        Assert.Equal("V1", payload.VendorErrorCode);
        Assert.Equal("vendor", payload.VendorId);
        Assert.Equal("info", payload.Info);
        Assert.Equal(ReportedAt, payload.Timestamp.ToDateTime());
    }

    [Fact]
    public async Task StoreAndMatchConnectorWithoutAnEvse()
    {
        var service = CreateService();

        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(
                EvseId: null,
                ConnectorId: 1,
                Status: ConnectorStatus.Preparing,
                Timestamp: ReportedAt));
        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(
                EvseId: null,
                ConnectorId: 1,
                Status: ConnectorStatus.Charging,
                Timestamp: ReportedAt.AddSeconds(10)));

        _context.ChangeTracker.Clear();
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Null(connector.EvseId);
        Assert.Equal(ConnectorStatus.Charging, connector.ConnectorStatus);
        Assert.Equal(ReportedAt.AddSeconds(10), connector.ModifiedAt);
        Assert.Equal(2, _emitter.Events.Count);
        Assert.All(_emitter.Events, emitted =>
        {
            var payload = Assert.IsType<StatusNotificationEvent>(emitted.Payload);
            Assert.False(payload.HasEvseId);
            Assert.Equal(1, payload.ConnectorId);
        });
    }

    [Fact]
    public async Task IgnoreAReportOlderThanTheStoredStatus()
    {
        var service = CreateService();

        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(2, 1, ConnectorStatus.Faulted, ReportedAt));
        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(2, 1, ConnectorStatus.Available, ReportedAt.AddSeconds(-1)));

        _context.ChangeTracker.Clear();
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Equal(ConnectorStatus.Faulted, connector.ConnectorStatus);
        Assert.Equal(ReportedAt, connector.ModifiedAt);
        Assert.Single(_emitter.Events);
    }

    [Fact]
    public async Task ApplyAnEarlierReportToAConnectorThatHasNoStatusYet()
    {
        var station = await _context.Set<DbChargingStation>().SingleAsync();
        station.EvseConnectors.Add(new EvseConnector
        {
            EvseId = 2,
            ConnectorId = 1,
            ConnectorType = "cCCS2",
            ModifiedAt = ReportedAt,
        });
        await _context.SaveChangesAsync();

        await CreateService().ProcessNotification(
            "station-1",
            new ConnectorStatusReport(2, 1, ConnectorStatus.Faulted, ReportedAt.AddMinutes(-1)));

        _context.ChangeTracker.Clear();
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Equal(ConnectorStatus.Faulted, connector.ConnectorStatus);
        Assert.Equal(ReportedAt.AddMinutes(-1), connector.ModifiedAt);
        Assert.Single(_emitter.Events);
    }

    [Fact]
    public async Task ApplyAReportWithTheSameTimestamp()
    {
        var service = CreateService();

        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(2, 1, ConnectorStatus.Preparing, ReportedAt));
        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(2, 1, ConnectorStatus.Charging, ReportedAt));

        _context.ChangeTracker.Clear();
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Equal(ConnectorStatus.Charging, connector.ConnectorStatus);
        Assert.Equal(ReportedAt, connector.ModifiedAt);
        Assert.Equal(2, _emitter.Events.Count);
        var payload = Assert.IsType<StatusNotificationEvent>(_emitter.Events[1].Payload);
        Assert.Equal("Charging", payload.ConnectorStatus);
    }

    [Fact]
    public async Task CorrectAFutureTimestampToServerTime()
    {
        var service = CreateService();

        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(2, 1, ConnectorStatus.Occupied, ReportedAt.AddMinutes(10)));

        _context.ChangeTracker.Clear();
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Equal(ReportedAt, connector.ModifiedAt);
        var payload = Assert.IsType<StatusNotificationEvent>(Assert.Single(_emitter.Events).Payload);
        Assert.Equal(ReportedAt, payload.Timestamp.ToDateTime());
    }

    [Fact]
    public async Task ReplaceAllFaultFieldsOnALaterReport()
    {
        var service = CreateService();

        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(
                EvseId: 2,
                ConnectorId: 1,
                Status: ConnectorStatus.Faulted,
                Timestamp: ReportedAt,
                ErrorCode: "E1",
                VendorErrorCode: "V1",
                VendorId: "vendor",
                Info: "info"));
        await service.ProcessNotification(
            "station-1",
            new ConnectorStatusReport(
                EvseId: 2,
                ConnectorId: 1,
                Status: ConnectorStatus.Available,
                Timestamp: ReportedAt.AddSeconds(1)));

        _context.ChangeTracker.Clear();
        var connector = await _context.Set<EvseConnector>().SingleAsync();
        Assert.Equal(ConnectorStatus.Available, connector.ConnectorStatus);
        Assert.Null(connector.ErrorCode);
        Assert.Null(connector.VendorErrorCode);
        Assert.Null(connector.VendorId);
        Assert.Null(connector.Info);
        Assert.Equal(2, _emitter.Events.Count);
        var first = Assert.IsType<StatusNotificationEvent>(_emitter.Events[0].Payload);
        Assert.Equal("E1", first.ErrorCode);
        var second = Assert.IsType<StatusNotificationEvent>(_emitter.Events[1].Payload);
        Assert.False(second.HasErrorCode);
        Assert.False(second.HasVendorErrorCode);
        Assert.False(second.HasVendorId);
        Assert.False(second.HasInfo);
    }

    public void Dispose() => _context.Dispose();

    private StatusNotificationService CreateService() => new(
        _context,
        _emitter,
        new StatusNotificationEventMapper(),
        _timeProvider,
        NullLogger<StatusNotificationService>.Instance);

    private static ConnectorStatusReport CreateRequest() => new(
        EvseId: 2,
        ConnectorId: 1,
        Status: ConnectorStatus.Available,
        Timestamp: ReportedAt);

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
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
