using Medinilla.Core.Ocpp201.Actions;
using Medinilla.Core.Ocpp201.Commands;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1.Exceptions;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using System.Text;

namespace Medinilla.Core.Ocpp201.v1;

public class OcppCallRouter(
    ILogger<OcppCallRouter> _logger,
    IRouterServices services,
    IChargingStationBootingService chargingStationBootingService,
    IOcppActionsFactory actionsFactory,
    IOcppChargerCommandFactory commandFactory,
    BaseOcppRoutingTable outboundTable,
    ICommandExecutionService executionService,
    IChargerTransport transport,
    IChargerLocationStore locationStore) : IOcppCallRouter
{
    public async Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default)
    {
        var messageString = Encoding.UTF8.GetString(frame.Payload);
        var parser = new OcppMessageParser();
        try
        {
            parser.LoadRaw(messageString);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while parsing OCPP message. Payload: {Payload}", messageString);
            return;
        }

        switch (parser.GetMessageType())
        {
            case OcppJMessageType.CALL:
            {
                var call = parser.ParseCall();
                var connection = new ChargerConnection(frame.RoutingKey, frame.ConnectionId, frame.ConnectedAtUnixMs);
                var update = await locationStore
                    .ObserveAsync(frame.ChargerId, connection, ct)
                    .ConfigureAwait(false);
                if (update == LocationUpdate.Stale)
                {
                    _logger.LogDebug(
                        "Ignoring stale connection {ConnectionId} for {Charger}.",
                        connection.ConnectionId,
                        frame.ChargerId);
                }

                await HandleInboundCallAsync(frame, call, ct).ConfigureAwait(false);
                return;
            }

            case OcppJMessageType.CALL_RESULT:
            {
                var result = parser.ParseResult();
                await HandleOutboundReplyAsync(frame.ChargerId, result).ConfigureAwait(false);
                return;
            }

            case OcppJMessageType.CALL_ERROR:
            {
                var error = parser.ParseError();
                await HandleOutboundReplyAsync(frame.ChargerId, error).ConfigureAwait(false);
                return;
            }

            default:
            {
                await RejectUnsupportedMessageTypeAsync(frame, parser.TryExtractMessageId() ?? "Unknown", ct)
                    .ConfigureAwait(false);
                return;
            }
        }
    }

    public Task HandleConnectAsync(string chargerId, ChargerConnection connection, CancellationToken ct = default)
        => locationStore.ObserveAsync(chargerId, connection, ct, bypassRefreshThrottle: true);

    public async Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default)
    {
        var removed = await locationStore.TryRemoveAsync(chargerId, connectionId, ct).ConfigureAwait(false);
        if (removed || await locationStore.GetAsync(chargerId, ct).ConfigureAwait(false) is null)
        {
            await chargingStationBootingService.DisconnectClient(chargerId).ConfigureAwait(false);
        }
    }

    public async Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default)
    {
        var connection = await locationStore.GetAsync(chargerId, ct).ConfigureAwait(false)
            ?? throw new ChargerNotConnectedException(chargerId);

        await executionService.RegisterExecution(chargerId, request.MessageId, request.Action).ConfigureAwait(false);

        var payload = Encoding.UTF8.GetBytes(request.Serialize());
        try
        {
            await outboundTable.Add(request.MessageId, request.Action).ConfigureAwait(false);
            await transport.SendAsync(chargerId, connection, payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not dispatch CALL {MessageId} to {Charger}.", request.MessageId, chargerId);
            await RecordOutboundFailureAsync(chargerId, request.MessageId, request.Action).ConfigureAwait(false);
            throw;
        }
    }

    private async Task HandleInboundCallAsync(IngressFrame frame, OcppCallRequest call, CancellationToken ct)
    {
        var result = await HandleCall(frame.ChargerId, call).ConfigureAwait(false);
        var responseBytes = result?.Error?.ToByteArray() ?? result?.Result?.ToByteArray();
        if (responseBytes is null)
        {
            return;
        }

        await SendReplyAsync(frame, responseBytes, ct).ConfigureAwait(false);
    }

    private Task RejectUnsupportedMessageTypeAsync(
        IngressFrame frame,
        string messageId,
        CancellationToken ct = default)
    {
        var error = new OcppCallError(
            messageId,
            OcppCallError.ErrorCodes.MessageTypeNotSupported,
            "Unsupported OCPP message type.",
            "{}");
        return SendReplyAsync(frame, error.ToByteArray(), ct);
    }

    private async Task HandleOutboundReplyAsync(
        string chargerId,
        BaseOcppMessage message)
    {
        var action = await outboundTable.TryGetValue(message.MessageId).ConfigureAwait(false);
        if (action is null)
        {
            _logger.LogError(
                "Received message reply, however in-flight message was not present in our table. Message ID: {msgId}, Client ID: {clientId}",
                message.MessageId,
                chargerId);
            return;
        }

        await outboundTable.Remove(message.MessageId).ConfigureAwait(false);

        switch (message)
        {
            case OcppCallResult result:
                await HandleCallResultReplyAsync(chargerId, action, result).ConfigureAwait(false);
                break;

            case OcppCallError error:
                await HandleCallErrorReplyAsync(chargerId, action, error).ConfigureAwait(false);
                break;
        }

        _logger.LogInformation(
            "Response: action={action} msgId={msgId} ci={ci}",
            action,
            message.MessageId,
            chargerId);
    }

    private async Task<RpcResult?> HandleCall(string clientIdentifier, OcppCallRequest ocppCall)
    {
        _logger.LogInformation("Received OCPP Call: {Action} - from {Client}", ocppCall.Action, clientIdentifier);

        var ocppAction = actionsFactory.GetAction(ocppCall.Action);
        if (ocppAction is null)
        {
            _logger.LogError("Invalid action '{Action}' - Not implemented.", ocppCall.Action);
            return new RpcResult
            {
                Error = ocppCall.CreateErrorResult<object>(OcppCallError.ErrorCodes.NotImplemented, $"Action {ocppCall.Action} is not implemented on our end."),
                Result = null,
                ReturnToCS = true
            };
        }

        if (!await ValidateRouting(clientIdentifier, ocppCall.Action))
        {
            _logger.LogError("Could not validate message from {clientIdentifier}: {action}", clientIdentifier, ocppCall.Action);
            return new RpcResult
            {
                Result = null,
                Error = OcppCallError.SecurityError(ocppCall.MessageId),
                ReturnToCS = true
            };
        }

        try
        {
            return await ocppAction.Execute(ocppCall, clientIdentifier);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while trying to handle OCPP CALL: Client {Client}", clientIdentifier);
            return new RpcResult
            {
                Error = OcppCallError.InternalError(ocppCall.MessageId),
                Result = null,
                ReturnToCS = true,
            };
        }
    }

    private async Task SendReplyAsync(IngressFrame frame, byte[] payload, CancellationToken ct)
    {
        var current = await locationStore.GetAsync(frame.ChargerId, ct).ConfigureAwait(false);
        var target = current ?? new ChargerConnection(frame.RoutingKey, frame.ConnectionId, frame.ConnectedAtUnixMs);

        try
        {
            await transport.SendAsync(frame.ChargerId, target, payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not send reply to {Charger}.", frame.ChargerId);
        }
    }

    private async Task HandleCallResultReplyAsync(string clientIdentifier, string action, OcppCallResult result)
    {
        var command = commandFactory.GetCommand(action);
        if (command is null)
        {
            _logger.LogError("Message {mid} is marked as {cmd}, but {cmd} is not implemented in our end.", result.MessageId, action, action);
            await executionService.SetExecutionResult(
                clientIdentifier,
                new ExecutionResult(result.MessageId, action, true, $"Action {action} is not implemented on our end.")).ConfigureAwait(false);
            return;
        }

        ExecutionOutcome outcome;
        try
        {
            outcome = await command.HandleResponse(clientIdentifier, result).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while handling charger response for {MessageId} ({Action}).", result.MessageId, action);
            await executionService.SetExecutionResult(
                clientIdentifier,
                new ExecutionResult(result.MessageId, action, true, "Error while handling charger response.")).ConfigureAwait(false);
            return;
        }

        await executionService.SetExecutionResult(
            clientIdentifier,
            new ExecutionResult(result.MessageId, action, outcome.Failed, outcome.Info)).ConfigureAwait(false);
    }

    private async Task HandleCallErrorReplyAsync(string clientIdentifier, string action, OcppCallError error)
    {
        _logger.LogError("({Action}) {mi}: Errored: {err}, Error Details: {errd}, Error Code: {errc}",
            action, error.MessageId, error.ErrorDescription, error.ErrorDetails ?? "None", error.ErrorCode);

        await executionService.SetExecutionResult(
            clientIdentifier,
            new ExecutionResult(error.MessageId, action, true, error.ErrorDescription)).ConfigureAwait(false);
    }

    private async Task RecordOutboundFailureAsync(string chargerId, string messageId, string action)
    {
        try
        {
            await executionService.SetExecutionResult(
                chargerId,
                new ExecutionResult(messageId, action, true, "Error contacting charging station")).ConfigureAwait(false);
        }
        finally
        {
            await outboundTable.Remove(messageId).ConfigureAwait(false);
        }
    }

    private async Task<bool> ValidateRouting(string clientIdentifier, string actionName)
    {
        if (actionName == OcppActionNames.BootNotification)
        {
            return true;
        }

        return await services.ValidateChargingStationAvailability(clientIdentifier);
    }
}
