using Medinilla.Adapters.Grpc.Contracts;
using Medinilla.Core.Services;

namespace Medinilla.Adapters.Grpc.Mapping;

public partial class MedinillaMapping
{
    public static ChargerStartCommand MapChargerStartCommand(
        Medinilla.Adapters.Grpc.Contracts.Service.RequestStartTransactionRequest request,
        Guid authorizationUserId,
        string messageId) => new(
            request.ClientIdentifier,
            request.HasEvseId ? request.EvseId : null,
            request.HasConnectorId ? request.ConnectorId : null,
            request.RemoteStartId,
            authorizationUserId,
            request.DurationSeconds,
            messageId);

    public static ChargerStopRequest MapChargerStopRequest(
        Medinilla.Adapters.Grpc.Contracts.Service.RequestStopTransactionRequest request,
        string messageId) => new(
            request.ClientIdentifier,
            request.TransactionId,
            messageId);

    public static ChargerResetRequest MapChargerResetRequest(
        Medinilla.Adapters.Grpc.Contracts.Service.ResetRequest request,
        string messageId) => new(
            request.ClientIdentifier,
            MapResetMode(request.Type),
            request.HasEvseId ? request.EvseId : null,
            messageId);

    public static ChargerResetMode MapResetMode(ResetType type) => type switch
    {
        ResetType.WhenIdle => ChargerResetMode.WhenIdle,
        ResetType.Forced => ChargerResetMode.Forced,
        _ => ChargerResetMode.Graceful,
    };
}
