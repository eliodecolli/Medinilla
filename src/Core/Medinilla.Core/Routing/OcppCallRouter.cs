using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text;

namespace Medinilla.Core.Routing;

public class OcppCallRouter(
    ILogger<OcppCallRouter> _logger,
    [FromKeyedServices] OcppProtocolProfile profile,
    IRouterServices services,
    [FromKeyedServices] IOcppActionsFactory actionsFactory,
    [FromKeyedServices] IOcppChargerCommandFactory commandFactory,
    BaseOcppRoutingTable outboundTable,
    ICommandExecutionService executionService,
    IChargerTransport transport,
    IChargerRouteTable routeTable) : IOcppCallRouter
{
    public async Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default)
    {
        var messageString = Encoding.UTF8.GetString(frame.Payload);
        var parser = new OcppMessageParser();

        OcppJMessageType messageType;
        try
        {
            parser.LoadRaw(messageString);
            messageType = parser.GetMessageType();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while parsing OCPP message from {Charger} ({Length} characters).", frame.ChargerId, messageString.Length);
            await HandleInvalidFrameAsync(frame, parser, ct).ConfigureAwait(false);
            return;
        }

        switch (messageType)
        {
            case OcppJMessageType.CALL:
            {
                OcppCallRequest call;
                try
                {
                    call = parser.ParseCall();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while parsing OCPP CALL message. Payload: {Payload}", messageString);
                    await RejectInvalidCallAsync(frame, parser.TryExtractMessageId(), ct).ConfigureAwait(false);
                    return;
                }

                await HandleInboundCallAsync(frame, call, ct).ConfigureAwait(false);
                return;
            }

            case OcppJMessageType.CALL_RESULT:
            {
                OcppCallResult result;
                try
                {
                    result = parser.ParseResult();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while parsing OCPP CALL_RESULT message.");
                    return;
                }

                await HandleOutboundReplyAsync(frame.ChargerId, result).ConfigureAwait(false);
                return;
            }

            case OcppJMessageType.CALL_ERROR:
            {
                OcppCallError error;
                try
                {
                    error = parser.ParseError();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while parsing OCPP CALL_ERROR message.");
                    return;
                }

                await HandleOutboundReplyAsync(frame.ChargerId, error).ConfigureAwait(false);
                return;
            }

            default:
            {
                if (!profile.ReplyToUnknownMessageType)
                {
                    _logger.LogWarning("Ignoring unsupported OCPP message type. Payload: {Payload}", messageString);
                    return;
                }

                var messageId = parser.TryExtractMessageId();
                if (messageId is null)
                {
                    _logger.LogError("Dropped OCPP message with unreadable message ID. Payload: {Payload}", messageString);
                    return;
                }

                await RejectUnsupportedMessageTypeAsync(frame, messageId, ct).ConfigureAwait(false);
                return;
            }
        }
    }

    public Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task EnsureReachableAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default) =>
        GetSupportedRouteAsync(chargerId, request, ct);

    private async Task<ChargerRoute> GetSupportedRouteAsync(
        string chargerId,
        OcppCallRequest request,
        CancellationToken ct)
    {
        var route = await routeTable.GetAsync(chargerId, ct).ConfigureAwait(false)
            ?? throw new ChargerNotConnectedException(chargerId);

        if (!string.Equals(route.Protocol, profile.Name, StringComparison.Ordinal))
        {
            var message =
                $"Charger '{chargerId}' is connected with protocol '{route.Protocol}', " +
                $"but action '{request.Action}' requires protocol '{profile.Name}'.";
            await executionService.RegisterExecution(chargerId, request.MessageId, request.Action).ConfigureAwait(false);
            await executionService.SetExecutionResult(
                chargerId,
                new ExecutionResult(request.MessageId, request.Action, true, message)).ConfigureAwait(false);
            throw new OcppProtocolNotSupportedException(route.Protocol, message);
        }

        return route;
    }

    public async Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default)
    {
        var route = await GetSupportedRouteAsync(chargerId, request, ct).ConfigureAwait(false);
        await executionService.RegisterExecution(chargerId, request.MessageId, request.Action).ConfigureAwait(false);

        var payload = Encoding.UTF8.GetBytes(request.Serialize());
        try
        {
            await outboundTable.Add(request.MessageId, request.Action).ConfigureAwait(false);
            await transport.SendAsync(chargerId, route, payload, ct).ConfigureAwait(false);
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

    private async Task HandleInvalidFrameAsync(IngressFrame frame, OcppMessageParser parser, CancellationToken ct)
    {
        var messageId = parser.TryExtractMessageId();
        if (messageId is null)
        {
            return;
        }

        OcppJMessageType messageType;
        try
        {
            messageType = parser.GetMessageType();
        }
        catch
        {
            return;
        }

        if (messageType == OcppJMessageType.CALL)
        {
            await RejectInvalidCallAsync(frame, messageId, ct).ConfigureAwait(false);
        }
    }

    private Task RejectInvalidCallAsync(IngressFrame frame, string? messageId, CancellationToken ct)
    {
        if (messageId is null)
        {
            return Task.CompletedTask;
        }

        var error = new OcppCallError(
            messageId,
            profile.Errors.FormatViolation,
            "Invalid OCPP message.",
            "{}");
        return SendReplyAsync(frame, error.ToByteArray(), ct);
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
        catch (InvalidOcppPayloadException ex)
        {
            _logger.LogError(ex, "Error while parsing OCPP payload for CALL {Action}: Client {Client}", ocppCall.Action, clientIdentifier);
            return new RpcResult
            {
                Error = new OcppCallError(
                    ocppCall.MessageId,
                    profile.Errors.FormatViolation,
                    "Invalid OCPP payload.",
                    "{}"),
                Result = null,
                ReturnToCS = true,
            };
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
        var target = await routeTable.GetAsync(frame.ChargerId, ct).ConfigureAwait(false)
            ?? new ChargerRoute(frame.RoutingKey, frame.ConnectionId, profile.Name);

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
        var command = commandFactory.GetCommand(action);
        var codeOnly = command?.HidesErrorText ?? false;
        if (codeOnly)
        {
            _logger.LogError("({Action}) {mi}: Errored: Error Code: {errc}",
                action, error.MessageId, error.ErrorCode);
        }
        else
        {
            _logger.LogError("({Action}) {mi}: Errored: {err}, Error Details: {errd}, Error Code: {errc}",
                action, error.MessageId, error.ErrorDescription, error.ErrorDetails ?? "None", error.ErrorCode);
        }

        if (command is not null)
        {
            try
            {
                await command.HandleError(clientIdentifier, error).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while handling charger error reply for {MessageId} ({Action}).",
                    error.MessageId, action);
            }
        }

        await executionService.SetExecutionResult(
            clientIdentifier,
            new ExecutionResult(
                error.MessageId,
                action,
                true,
                codeOnly ? error.ErrorCode : error.ErrorDescription)).ConfigureAwait(false);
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
