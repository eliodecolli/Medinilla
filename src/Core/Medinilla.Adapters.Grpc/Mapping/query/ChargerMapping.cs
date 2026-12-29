using Google.Protobuf.WellKnownTypes;
using Medinilla.Core.Ocpp201.Contracts;
using Medinilla.Adapters.Grpc.Contracts.Query;

namespace Medinilla.Adapters.Grpc.Mapping;

public partial class MedinillaMapping
{
    public static Charger MapCharger(ChargerReadModel cs) => new()
    {
        ClientIdentifier = cs.ClientIdentifier,
        Vendor = cs.Vendor,
        Model = cs.Model,
        RegistrationStatus = cs.RegistrationStatus.ToString(),
        Connected = cs.Connected,
        LatestBootNotificationReason = cs.LatestBootNotificationReason,
        CreatedAt = Timestamp.FromDateTime(ToUtc(cs.CreatedAt)),
        ModifiedAt = cs.ModifiedAt.HasValue
            ? Timestamp.FromDateTime(ToUtc(cs.ModifiedAt.Value))
            : null,
        AccountId = cs.AccountId.ToString(),
        Alias = cs.Alias ?? string.Empty,
        Location = cs.Location ?? string.Empty,
        Connectors = { cs.Connectors.Select(MapConnector) },
    };

    private static Connector MapConnector(ConnectorReadModel ec) => new()
    {
        EvseId = ec.EvseId,
        ConnectorId = ec.ConnectorId,
        ConnectorStatus = ec.ConnectorStatus,
        ConnectorType = ec.ConnectorType ?? string.Empty,
        ModifiedAt = Timestamp.FromDateTime(ToUtc(ec.ModifiedAt)),
    };

    private static DateTime ToUtc(DateTime dt) =>
        DateTime.SpecifyKind(dt, DateTimeKind.Utc);
}
