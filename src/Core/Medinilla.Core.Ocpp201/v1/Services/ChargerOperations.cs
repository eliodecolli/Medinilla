using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using OcppIdTokenType = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.IdTokenType;

namespace Medinilla.Core.Ocpp201.v1.Services;

public sealed class ChargerOperations(
    [FromKeyedServices] IOcppCallRouter router) : IChargerOperations
{
    public void CheckStart(ChargerStartCommand command) =>
        ValidateStart(command.ConnectorId);

    public Task StartAsync(ChargerStartRequest request)
    {
        ValidateStart(request.ConnectorId);

        return SubmitAsync(
            request.ClientIdentifier,
            new OcppCallRequest(
                request.MessageId,
                OcppActionNames.RequestStartTransaction,
                OcppPayloadSerializer.SerializePayload(MapRequestStartTransaction(request))));
    }

    public Task StopAsync(ChargerStopRequest request) =>
        SubmitAsync(
            request.ClientIdentifier,
            new OcppCallRequest(
                request.MessageId,
                OcppActionNames.RequestStopTransaction,
                OcppPayloadSerializer.SerializePayload(MapRequestStopTransaction(request))));

    public Task ResetAsync(ChargerResetRequest request)
    {
        if (request.Mode == ChargerResetMode.Forced)
        {
            throw new InvalidChargerCommandException(
                $"Reset type 'Forced' is not supported for OCPP protocol '{OcppProtocols.Ocpp201}'.");
        }

        return SubmitAsync(
            request.ClientIdentifier,
            new OcppCallRequest(
                request.MessageId,
                OcppActionNames.Reset,
                OcppPayloadSerializer.SerializePayload(MapReset(request))));
    }

    private static void ValidateStart(int? connectorId)
    {
        if (connectorId.HasValue)
        {
            throw new InvalidChargerCommandException(
                $"connector_id is not supported for OCPP protocol '{OcppProtocols.Ocpp201}'.");
        }
    }

    private Task SubmitAsync(string clientIdentifier, OcppCallRequest request) =>
        router.SubmitCallAsync(clientIdentifier, request);

    private static RequestStartTransactionRequest MapRequestStartTransaction(ChargerStartRequest request) => new()
    {
        EvseId = request.EvseId,
        RemoteStartId = request.RemoteStartId,
        IdToken = new IdToken
        {
            Token = request.Token.Token,
            Type = Enum.Parse<OcppIdTokenType>(request.Token.Type.ToString()),
        },
    };

    private static RequestStopTransactionRequest MapRequestStopTransaction(ChargerStopRequest request) => new()
    {
        TransactionId = request.TransactionId,
    };

    private static ResetRequest MapReset(ChargerResetRequest request) => new()
    {
        Type = request.Mode switch
        {
            ChargerResetMode.Graceful => ResetEnum.Immediate,
            ChargerResetMode.WhenIdle => ResetEnum.OnIdle,
            _ => throw new ArgumentOutOfRangeException(nameof(request.Mode), request.Mode, null),
        },
        EvseId = request.EvseId,
    };
}
