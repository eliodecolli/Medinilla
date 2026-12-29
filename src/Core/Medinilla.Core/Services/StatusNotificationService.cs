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
    ILogger<StatusNotificationService> logger) : IStatusNotificationService
{
    public async Task ProcessNotification(string clientIdentifier, ConnectorStatusReport report)
    {
        logger.LogInformation(
            "{ci}: Status Notification Event Received - Connector Id: {cii} - Status: {cs}",
            clientIdentifier,
            report.ConnectorId,
            report.Status);

        var chargingStation = await context.GetChargingStation(clientIdentifier);
        var evseConnector = GetEvseConnector(chargingStation, report);

        ProcessStatusNotification(chargingStation, evseConnector);
        await context.SaveChangesAsync();

        var snapshot = new StatusNotificationSnapshot(
            clientIdentifier,
            chargingStation.AccountId,
            evseConnector.EvseId,
            evseConnector.ConnectorId,
            evseConnector.ConnectorStatus,
            ToUtc(evseConnector.ModifiedAt));

        var completedAtUtc = DateTimeOffset.UtcNow;
        await eventEmitter.TryEmitAsync(
            WebhookEventTypes.ConnectorStatus,
            completedAtUtc,
            () => statusNotificationEventMapper.Map(snapshot));
    }

    private static EvseConnector GetEvseConnector(
        ChargingStation chargingStation,
        ConnectorStatusReport report)
    {
        return new EvseConnector
        {
            ChargingStationId = chargingStation.Id,
            ConnectorId = report.ConnectorId ?? 1,
            EvseId = report.EvseId ?? 0,
            ConnectorStatus = report.Status,
            ModifiedAt = report.Timestamp ?? DateTime.UtcNow,
        };
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static void ProcessStatusNotification(
        ChargingStation chargingStation,
        EvseConnector evseConnector)
    {
        var connector = chargingStation.EvseConnectors
            .AsQueryable()
            .FirstOrDefault(c =>
                c.ChargingStationId == evseConnector.ChargingStationId &&
                c.EvseId == evseConnector.EvseId &&
                c.ConnectorId == evseConnector.ConnectorId);

        if (connector is null)
        {
            chargingStation.EvseConnectors.Add(evseConnector);
        }
        else
        {
            connector.ConnectorStatus = evseConnector.ConnectorStatus;
            connector.ModifiedAt = evseConnector.ModifiedAt;
        }
    }
}
