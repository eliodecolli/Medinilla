using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.Commands.Ocpp201;

internal sealed class RequestStartTransactionCommand(ILogger<RequestStartTransactionCommand> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.RequestStartTransaction;

    public async Task HandleError(string clientIdentifier, OcppCallError error, ICommandExecutionService executionService)
    {
        log.LogError("(RequestStartTransaction) {mi}: Errored: {err}, Error Details: {errd}, Error Code: {errc}",
            error.MessageId, error.ErrorDescription, error.ErrorDetails ?? "None", error.ErrorCode);

        await executionService.SetExecutionResult(clientIdentifier, new ExecutionResult(error.MessageId, Action, true, error.ErrorDescription));
    }

    public async Task HandleResponse(string clientIdentifier, OcppCallResult result, ICommandExecutionService executionService)
    {
        var response = result.As<RequestStartTransactionResponse>();
        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);

            await executionService.SetExecutionResult(clientIdentifier,
                new ExecutionResult(result.MessageId, Action, true, "Incoming charger response could not be serialized."));

            return;
        }

        var failed = response.Status != RequestStartStopStatusEnum.Accepted;
        var info = response.StatusInfo is null
            ? response.Status.ToString()
            : $"{response.Status} ({response.StatusInfo.ReasonCode}: {response.StatusInfo.AdditionalInfo})";

        log.LogInformation("(RequestStartTransaction) {mi}: status={status}, transactionId={txId}",
            result.MessageId, info, response.TransactionId ?? "None");

        await executionService.SetExecutionResult(clientIdentifier,
            new ExecutionResult(result.MessageId, Action, failed, info));
    }
}