using Medinilla.Core.Actions;
using Medinilla.Core.Commands;
using Medinilla.Core.Interfaces;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.Interfaces.Services;
using Medinilla.Core.v1.Exceptions;
using Medinilla.DataTypes.Core;
using Medinilla.Infrastructure;
using Medinilla.Infrastructure.WAMP;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text;

namespace Medinilla.Core.v1;

public class OcppCallRouter(
    ILogger<OcppCallRouter> _logger,
    IRouterServices services,
    IChargingStationBootingService chargingStationBootingService,
    IOcppActionsFactory actionsFactory,
    IOcppChargerCommandFactory commandFactory,
    BaseOcppRoutingTable outboundTable,
    ICommandExecutionService executionService,
    IOcppCallSequencer sequencer,
    IChargerTransport transport) : IOcppCallRouter
{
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
            _logger.LogError("Could not validate message from {clientIdentifier}: {action}", clientIdentifier,  ocppCall.Action);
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

    private async Task DispatchCommandReplyAsync<TMessage>(
        string clientIdentifier,
        TMessage message,
        Func<IOcppChargerCommand, Task> dispatch)
        where TMessage : BaseOcppMessage
    {

        var pending = await outboundTable.TryGetValue(message.MessageId).ConfigureAwait(false);
        if (pending is not null)
        {
            var command = commandFactory.GetCommand(pending);
            if (command is null)
            {
                _logger.LogError("Message {mid} is marked as {cmd}, but {cmd} is not implemented in our end.", message.MessageId, pending, pending);
                return;
            }

            await outboundTable.Remove(message.MessageId);
            await dispatch(command);

            _logger.LogInformation("Response: action={action} msgId={msgId} ci={ci}",
                pending,
                message.MessageId,
                clientIdentifier);
        }
        else
        {
            _logger.LogError("Received message reply, however in-flight message was not present in our table. Message ID: {msgId}, Client ID: {clientId}", message.MessageId, clientIdentifier);
        }
    }
    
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
                await HandleInboundCallAsync(frame, call, ct).ConfigureAwait(false);
                return;
            }

            case OcppJMessageType.CALL_RESULT:
            {
                var result = parser.ParseResult();
                await HandleOutboundReplyAsync(
                    frame,
                    result,
                    cmd => cmd.HandleResponse(frame.ChargerId, result, executionService),
                    ct).ConfigureAwait(false);
                return;
            }

            case OcppJMessageType.CALL_ERROR:
            {
                var error = parser.ParseError();
                await HandleOutboundReplyAsync(
                    frame,
                    error,
                    cmd => cmd.HandleError(frame.ChargerId, error, executionService),
                    ct).ConfigureAwait(false);
                return;
            }

            default:
            {
                var error = new OcppCallError(
                    parser.TryExtractMessageId() ?? "Unknown",
                    OcppCallError.ErrorCodes.MessageTypeNotSupported,
                    "Unsupported OCPP message type.",
                    "{}");

                await SendFrameAsync(frame, error.ToByteArray(), ct).ConfigureAwait(false);
                return;
            }
        }
    }

    private async Task HandleInboundCallAsync(IngressFrame frame, OcppCallRequest call, CancellationToken ct)
    {
        var active = new ActiveCall(call.MessageId, frame.ConnectionId);

        if (!await sequencer.TryActivateInboundAsync(frame.ChargerId, active, ct).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Duplicate inbound CALL {MessageId} from {Charger} on connection {ConnectionId}.",
                call.MessageId,
                frame.ChargerId,
                frame.ConnectionId);

            var duplicate = new OcppCallError(
                call.MessageId,
                OcppCallError.ErrorCodes.GenericError,
                "Duplicate inbound CALL.",
                "{}");

            await SendFrameAsync(frame, duplicate.ToByteArray(), ct).ConfigureAwait(false);
            return;
        }

        var result = await HandleCall(frame.ChargerId, call).ConfigureAwait(false);
        var responseBytes = result?.Error?.ToByteArray() ?? result?.Result?.ToByteArray();

        if (responseBytes is null)
        {
            await sequencer.ReleaseAsync(CallDirection.Inbound, frame.ChargerId, active, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            await SendFrameAsync(frame, responseBytes, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The reply was not handed off. Keep the key; its TTL releases it.
            _logger.LogError(ex, "Could not send reply for {MessageId} to {Charger}.", call.MessageId, frame.ChargerId);
            return;
        }

        await sequencer.ReleaseAsync(CallDirection.Inbound, frame.ChargerId, active, ct).ConfigureAwait(false);
    }

    private async Task HandleOutboundReplyAsync<TMessage>(
        IngressFrame frame,
        TMessage message,
        Func<IOcppChargerCommand, Task> dispatch,
        CancellationToken ct)
        where TMessage : BaseOcppMessage
    {
        var active = await sequencer.GetActiveAsync(CallDirection.Outbound, frame.ChargerId, ct).ConfigureAwait(false);

        if (active is not { } pending
            || pending.MessageId != message.MessageId
            || pending.ConnectionId != frame.ConnectionId)
        {
            _logger.LogWarning(
                "Dropping reply {MessageId} from {Charger}: no matching active outbound CALL on connection {ConnectionId}.",
                message.MessageId,
                frame.ChargerId,
                frame.ConnectionId);
            return;
        }

        try
        {
            await DispatchCommandReplyAsync(frame.ChargerId, message, dispatch).ConfigureAwait(false);
        }
        finally
        {
            await sequencer.ReleaseAsync(CallDirection.Outbound, frame.ChargerId, pending, ct).ConfigureAwait(false);
        }
    }

    private Task SendFrameAsync(IngressFrame frame, byte[] payload, CancellationToken ct) =>
        transport.SendAsync(frame.ChargerId, new ChargerConnection(frame.ResponseQueue, frame.ConnectionId), payload, ct);

    public Task HandleConnectAsync(string chargerId, string connectionId, CancellationToken ct = default)
        => sequencer.SignalReadyAsync(chargerId, ct);

    public async Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default)
    {
        foreach (var direction in new[] { CallDirection.Inbound, CallDirection.Outbound })
        {
            var active = await sequencer.GetActiveAsync(direction, chargerId, ct).ConfigureAwait(false);
            if (active is not { } call || call.ConnectionId != connectionId)
            {
                continue;
            }

            var released = await sequencer.ReleaseAsync(direction, chargerId, call, ct).ConfigureAwait(false);
            if (released && direction == CallDirection.Outbound)
            {
                var action = await GetActionAsync(call.MessageId).ConfigureAwait(false);
                await executionService.SetExecutionResult(
                    chargerId,
                    new ExecutionResult(call.MessageId, action, true, "Error contacting charging station")).ConfigureAwait(false);
                await outboundTable.Remove(call.MessageId).ConfigureAwait(false);
            }
        }

        var route = await transport.LocateAsync(chargerId, ct).ConfigureAwait(false);
        if (route is null || route.ConnectionId == connectionId)
        {
            await chargingStationBootingService.DisconnectClient(chargerId).ConfigureAwait(false);
        }
    }

    public async Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default)
    {
        var connection = await transport.LocateAsync(chargerId, ct).ConfigureAwait(false)
            ?? throw new ChargerNotConnectedException(chargerId);

        await executionService.RegisterExecution(chargerId, request.MessageId, request.Action).ConfigureAwait(false);

        var payload = Encoding.UTF8.GetBytes(request.Serialize());
        try
        {
            await sequencer.EnqueueOutboundAsync(
                chargerId,
                new OutboundCall(request.MessageId, request.Action, payload),
                ct).ConfigureAwait(false);
        }
        catch
        {
            await executionService.SetExecutionResult(
                chargerId,
                new ExecutionResult(request.MessageId, request.Action, true, "Error contacting charging station")).ConfigureAwait(false);
            throw;
        }
    }

    public async Task DispatchReadyAsync(string chargerId, CancellationToken ct = default)
    {
        var connection = await transport.LocateAsync(chargerId, ct).ConfigureAwait(false);
        if (connection is null)
        {
            return;
        }

        var call = await sequencer.TryClaimNextOutboundAsync(chargerId, connection.ConnectionId, ct).ConfigureAwait(false);
        if (call is null)
        {
            return;
        }

        try
        {
            await outboundTable.Add(call.MessageId, call.Action).ConfigureAwait(false);
            await transport.SendAsync(chargerId, connection, call.Payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not dispatch CALL {MessageId} to {Charger}.", call.MessageId, chargerId);

            try
            {
                await executionService.SetExecutionResult(
                    chargerId,
                    new ExecutionResult(call.MessageId, call.Action, true, "Error contacting charging station")).ConfigureAwait(false);

                await outboundTable.Remove(call.MessageId).ConfigureAwait(false);
            }
            finally
            {
                await sequencer.ReleaseAsync(
                    CallDirection.Outbound,
                    chargerId,
                    new ActiveCall(call.MessageId, connection.ConnectionId),
                    ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<string> GetActionAsync(string messageId) =>
        await outboundTable.TryGetValue(messageId).ConfigureAwait(false) ?? string.Empty;

    private async Task<bool> ValidateRouting(string clientIdentifier, string actionName)
    {
        if (actionName == OcppActionNames.BootNotification)
        {
            return true;
        }

        return await services.ValidateChargingStationAvailability(clientIdentifier);
    }
}
