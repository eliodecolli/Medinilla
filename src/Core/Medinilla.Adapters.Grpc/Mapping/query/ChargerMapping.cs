using Google.Protobuf.WellKnownTypes;
using Medinilla.Core.Services;
using Medinilla.Adapters.Grpc.Contracts.Query;

namespace Medinilla.Adapters.Grpc.Mapping;

public partial class MedinillaMapping
{
    public static Charger MapCharger(ChargerReadModel cs)
    {
        var mapped = new Charger
        {
            ClientIdentifier = cs.ClientIdentifier,
            Vendor = cs.Vendor,
            Model = cs.Model,
            RegistrationStatus = cs.RegistrationStatus.ToString(),
            Connected = cs.Connected,
            Protocol = cs.Protocol ?? string.Empty,
            LatestBootNotificationReason = cs.LatestBootNotificationReason ?? string.Empty,
            CreatedAt = Timestamp.FromDateTime(ToUtc(cs.CreatedAt)),
            ModifiedAt = cs.ModifiedAt.HasValue
                ? Timestamp.FromDateTime(ToUtc(cs.ModifiedAt.Value))
                : null,
            AccountId = cs.AccountId.ToString(),
            Alias = cs.Alias ?? string.Empty,
            Location = cs.Location ?? string.Empty,
            Connectors = { cs.Connectors.Select(MapConnector) },
            StatusUpdatedAt = cs.StatusUpdatedAt.HasValue
                ? Timestamp.FromDateTime(ToUtc(cs.StatusUpdatedAt.Value))
                : null,
        };

        if (cs.Status is not null)
        {
            mapped.Status = cs.Status.Value.ToString();
        }

        if (!string.IsNullOrWhiteSpace(cs.ErrorCode))
        {
            mapped.ErrorCode = cs.ErrorCode;
        }

        if (!string.IsNullOrWhiteSpace(cs.VendorErrorCode))
        {
            mapped.VendorErrorCode = cs.VendorErrorCode;
        }

        if (!string.IsNullOrWhiteSpace(cs.VendorId))
        {
            mapped.VendorId = cs.VendorId;
        }

        if (!string.IsNullOrWhiteSpace(cs.Info))
        {
            mapped.Info = cs.Info;
        }

        return mapped;
    }

    private static Connector MapConnector(ConnectorReadModel ec)
    {
        var mapped = new Connector
        {
            ConnectorId = ec.ConnectorId,
            ConnectorStatus = ec.ConnectorStatus?.ToString() ?? string.Empty,
            ConnectorType = ec.ConnectorType ?? string.Empty,
            ModifiedAt = Timestamp.FromDateTime(ToUtc(ec.ModifiedAt)),
        };

        if (ec.EvseId.HasValue)
        {
            mapped.EvseId = ec.EvseId.Value;
        }

        if (!string.IsNullOrWhiteSpace(ec.ErrorCode))
        {
            mapped.ErrorCode = ec.ErrorCode;
        }

        if (!string.IsNullOrWhiteSpace(ec.VendorErrorCode))
        {
            mapped.VendorErrorCode = ec.VendorErrorCode;
        }

        if (!string.IsNullOrWhiteSpace(ec.VendorId))
        {
            mapped.VendorId = ec.VendorId;
        }

        if (!string.IsNullOrWhiteSpace(ec.Info))
        {
            mapped.Info = ec.Info;
        }

        return mapped;
    }

    private static DateTime ToUtc(DateTime dt) =>
        DateTime.SpecifyKind(dt, DateTimeKind.Utc);
}
