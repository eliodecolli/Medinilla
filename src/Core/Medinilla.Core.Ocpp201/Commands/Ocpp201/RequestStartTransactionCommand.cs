using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Commands.Ocpp201;

internal sealed class RequestStartTransactionCommand(ILogger<RequestStartTransactionCommand> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.RequestStartTransaction;

    public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        var response = result.As<RequestStartTransactionResponse>();
        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);

            return Task.FromResult(ExecutionOutcome.Unreadable);
        }

        var failed = response.Status != RequestStartStopStatusEnum.Accepted;
        var info = response.StatusInfo.Describe(response.Status);

        log.LogInformation("(RequestStartTransaction) {mi}: status={status}, transactionId={txId}",
            result.MessageId, info, response.TransactionId ?? "None");

        return Task.FromResult(new ExecutionOutcome(failed, info));
    }
}
