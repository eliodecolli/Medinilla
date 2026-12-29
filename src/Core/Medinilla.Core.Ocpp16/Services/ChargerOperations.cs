using System.Globalization;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Ocpp16.Services;

public sealed class ChargerOperations(
    [FromKeyedServices] IOcppCallRouter router) : IChargerOperations
{
    public void CheckStart(ChargerStartCommand command) =>
        ValidateStart(command.EvseId, command.ConnectorId);

    public Task StartAsync(ChargerStartRequest request)
    {
        ValidateStart(request.EvseId, request.ConnectorId);

        return SubmitAsync(
            request.ClientIdentifier,
            new OcppCallRequest(
                request.MessageId,
                OcppActionNames.RemoteStartTransaction,
                OcppPayloadSerializer.SerializePayload(new RemoteStartTransactionRequest
                {
                    ConnectorId = request.ConnectorId,
                    IdTag = request.Token.Token,
                })));
    }

    public Task StopAsync(ChargerStopRequest request)
    {
        if (!int.TryParse(
                request.TransactionId,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var transactionId)
            || transactionId <= 0)
        {
            throw new InvalidChargerCommandException(
                $"transaction_id must be a positive whole number for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }

        return SubmitAsync(
            request.ClientIdentifier,
            new OcppCallRequest(
                request.MessageId,
                OcppActionNames.RemoteStopTransaction,
                OcppPayloadSerializer.SerializePayload(new RemoteStopTransactionRequest
                {
                    TransactionId = transactionId,
                })));
    }

    public Task ResetAsync(ChargerResetRequest request)
    {
        if (request.EvseId.HasValue)
        {
            throw new InvalidChargerCommandException(
                $"evse_id is not supported for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }

        var type = request.Mode switch
        {
            ChargerResetMode.Graceful => ResetTypeEnum.Soft,
            ChargerResetMode.Forced => ResetTypeEnum.Hard,
            ChargerResetMode.WhenIdle => throw new InvalidChargerCommandException(
                $"Reset type 'WhenIdle' is not supported for OCPP protocol '{OcppProtocols.Ocpp16}'."),
            _ => throw new ArgumentOutOfRangeException(nameof(request.Mode), request.Mode, null),
        };

        return SubmitAsync(
            request.ClientIdentifier,
            new OcppCallRequest(
                request.MessageId,
                OcppActionNames.Reset,
                OcppPayloadSerializer.SerializePayload(new ResetRequest
                {
                    Type = type,
                })));
    }

    private static void ValidateStart(int? evseId, int? connectorId)
    {
        if (evseId.HasValue)
        {
            throw new InvalidChargerCommandException(
                $"evse_id is not supported for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }

        if (connectorId is < 1)
        {
            throw new InvalidChargerCommandException(
                $"connector_id must be at least 1 for OCPP protocol '{OcppProtocols.Ocpp16}'.");
        }
    }

    private Task SubmitAsync(string clientIdentifier, OcppCallRequest request) =>
        router.SubmitCallAsync(clientIdentifier, request);
}
