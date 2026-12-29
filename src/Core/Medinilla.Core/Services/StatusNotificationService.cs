using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Services;

public sealed class StatusNotificationService(
    MedinillaOcppDbContext context,
    IApplicationEventEmitter eventEmitter,
    StatusNotificationEventMapper statusNotificationEventMapper,
    TimeProvider timeProvider,
    ILogger<StatusNotificationService> logger) : IStatusNotificationService
{
    private static readonly TimeSpan MaxClockAhead = TimeSpan.FromMinutes(5);

    public async Task ProcessNotification(string clientIdentifier, ConnectorStatusReport report)
    {
        logger.LogInformation(
            "{ci}: Status Notification Event Received - Connector Id: {cii} - Status: {cs}",
            clientIdentifier,
            report.ConnectorId,
            report.Status);

        var chargingStation = await context.GetChargingStation(clientIdentifier);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var timestamp = ResolveTimestamp(report.Timestamp, now);

        var snapshot = report.ConnectorId == 0 || report.EvseId == 0
            ? ApplyStationReport(chargingStation, report, timestamp)
            : ApplyConnectorReport(chargingStation, report, timestamp);

        if (snapshot is null)
            return;

        await context.SaveChangesAsync();

        var completedAtUtc = timeProvider.GetUtcNow();
        await eventEmitter.TryEmitAsync(
            WebhookEventTypes.ConnectorStatus,
            completedAtUtc,
            () => statusNotificationEventMapper.Map(snapshot));
    }

    private static DateTime ResolveTimestamp(DateTime? reportedAt, DateTime now)
    {
        var timestamp = reportedAt.HasValue ? ToUtc(reportedAt.Value) : now;
        return timestamp > now.Add(MaxClockAhead) ? now : timestamp;
    }

    private static StatusNotificationSnapshot? ApplyStationReport(
        ChargingStation chargingStation,
        ConnectorStatusReport report,
        DateTime timestamp)
    {
        if (chargingStation.StatusUpdatedAt is not null &&
            timestamp < ToUtc(chargingStation.StatusUpdatedAt.Value))
            return null;

        chargingStation.Status = report.Status;
        chargingStation.ErrorCode = report.ErrorCode;
        chargingStation.VendorErrorCode = report.VendorErrorCode;
        chargingStation.VendorId = report.VendorId;
        chargingStation.Info = report.Info;
        chargingStation.StatusUpdatedAt = timestamp;

        return new StatusNotificationSnapshot(
            chargingStation.ClientIdentifier,
            chargingStation.AccountId,
            EvseId: null,
            ConnectorId: 0,
            report.Status,
            timestamp,
            report.ErrorCode,
            report.VendorErrorCode,
            report.VendorId,
            report.Info);
    }

    private static StatusNotificationSnapshot? ApplyConnectorReport(
        ChargingStation chargingStation,
        ConnectorStatusReport report,
        DateTime timestamp)
    {
        var connector = chargingStation.EvseConnectors
            .AsQueryable()
            .FirstOrDefault(c =>
                c.ChargingStationId == chargingStation.Id &&
                c.EvseId == report.EvseId &&
                c.ConnectorId == report.ConnectorId);

        if (connector?.ConnectorStatus is not null && timestamp < ToUtc(connector.ModifiedAt))
            return null;

        if (connector is null)
        {
            connector = new EvseConnector
            {
                ChargingStationId = chargingStation.Id,
                EvseId = report.EvseId,
                ConnectorId = report.ConnectorId,
                ConnectorStatus = report.Status,
                ErrorCode = report.ErrorCode,
                VendorErrorCode = report.VendorErrorCode,
                VendorId = report.VendorId,
                Info = report.Info,
                ModifiedAt = timestamp,
            };
            chargingStation.EvseConnectors.Add(connector);
        }
        else
        {
            connector.ConnectorStatus = report.Status;
            connector.ErrorCode = report.ErrorCode;
            connector.VendorErrorCode = report.VendorErrorCode;
            connector.VendorId = report.VendorId;
            connector.Info = report.Info;
            connector.ModifiedAt = timestamp;
        }

        return new StatusNotificationSnapshot(
            chargingStation.ClientIdentifier,
            chargingStation.AccountId,
            connector.EvseId,
            connector.ConnectorId,
            report.Status,
            timestamp,
            connector.ErrorCode,
            connector.VendorErrorCode,
            connector.VendorId,
            connector.Info);
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
