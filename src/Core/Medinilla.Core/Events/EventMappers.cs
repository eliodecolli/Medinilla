using Google.Protobuf.WellKnownTypes;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Services;

namespace Medinilla.Core.Events;

/// <summary>
/// Builds <see cref="BootupEvent"/> from a successfully processed, accepted BootNotification.
/// Pure transformation: no database, clock, or other I/O.
/// </summary>
public sealed class BootupEventMapper
{
    public BootupEvent Map(
        Guid accountId,
        string chargerId,
        ChargerBoot boot,
        DateTime timestampUtc)
    {
        var @event = new BootupEvent
        {
            ChargerId = chargerId,
            AccountId = accountId.ToString("D"),
            VendorName = boot.Vendor ?? string.Empty,
            Model = boot.Model ?? string.Empty,
            Timestamp = Timestamp.FromDateTime(timestampUtc),
        };

        if (!string.IsNullOrWhiteSpace(boot.Reason))
        {
            @event.BootReason = boot.Reason;
        }

        if (!string.IsNullOrWhiteSpace(boot.SerialNumber))
        {
            @event.SerialNumber = boot.SerialNumber;
        }

        if (!string.IsNullOrWhiteSpace(boot.FirmwareVersion))
        {
            @event.FirmwareVersion = boot.FirmwareVersion;
        }

        return @event;
    }
}

/// <summary>
/// Builds <see cref="StatusNotificationEvent"/> from a committed StatusNotification.
/// Status events carry identity, status, and the reported timestamp only; connector
/// type belongs to registration inventory.
/// </summary>
public sealed class StatusNotificationEventMapper
{
    public StatusNotificationEvent Map(StatusNotificationSnapshot snapshot)
    {
        var @event = new StatusNotificationEvent
        {
            ChargerId = snapshot.ChargerId,
            AccountId = snapshot.AccountId.ToString("D"),
            ConnectorId = snapshot.ConnectorId,
            ConnectorStatus = snapshot.ConnectorStatus.ToString(),
            Timestamp = Timestamp.FromDateTime(snapshot.StatusTimestampUtc),
        };

        if (snapshot.EvseId.HasValue)
        {
            @event.EvseId = snapshot.EvseId.Value;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ErrorCode))
        {
            @event.ErrorCode = snapshot.ErrorCode;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.VendorErrorCode))
        {
            @event.VendorErrorCode = snapshot.VendorErrorCode;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.VendorId))
        {
            @event.VendorId = snapshot.VendorId;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Info))
        {
            @event.Info = snapshot.Info;
        }

        return @event;
    }
}

/// <summary>
/// Builds the shared <see cref="TransactionLifecycleEvent"/> from a materialized
/// transaction completion snapshot. Pure transformation only.
/// </summary>
public sealed class TransactionLifecycleEventMapper
{
    public TransactionLifecycleEvent Map(TransactionLifecycleSnapshot snapshot)
    {
        var @event = new TransactionLifecycleEvent
        {
            ChargerId = snapshot.ChargerId,
            AccountId = snapshot.AccountId.ToString("D"),
            TransactionId = snapshot.TransactionId,
            Timestamp = Timestamp.FromDateTime(snapshot.TimestampUtc),
        };

        if (snapshot.ConsumptionWh.HasValue)
        {
            @event.ConsumptionWh = (double)snapshot.ConsumptionWh.Value;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ReviewReason))
        {
            @event.ReviewReason = snapshot.ReviewReason;
        }

        return @event;
    }
}

/// <summary>
/// Builds <see cref="ChargerRegistrationCompletedEvent"/> from the committed
/// registration inventory snapshot. Pure transformation only.
/// </summary>
public sealed class ChargerRegistrationCompletedEventMapper
{
    public ChargerRegistrationCompletedEvent Map(ChargerRegistrationSnapshot snapshot)
    {
        var @event = new ChargerRegistrationCompletedEvent
        {
            ChargerId = snapshot.ChargerId,
            AccountId = snapshot.AccountId.ToString("D"),
            Timestamp = Timestamp.FromDateTime(snapshot.TimestampUtc),
        };

        foreach (var connector in snapshot.Connectors
                     .OrderBy(connector => connector.EvseId)
                     .ThenBy(connector => connector.ConnectorId))
        {
            var registeredConnector = new RegisteredConnector
            {
                EvseId = connector.EvseId,
                ConnectorId = connector.ConnectorId,
            };

            if (!string.IsNullOrWhiteSpace(connector.ConnectorType))
            {
                registeredConnector.ConnectorType = connector.ConnectorType;
            }

            @event.Connectors.Add(registeredConnector);
        }

        return @event;
    }
}
