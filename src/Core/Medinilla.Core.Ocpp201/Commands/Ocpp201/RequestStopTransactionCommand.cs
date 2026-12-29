using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Commands.Ocpp201;

internal sealed class RequestStopTransactionCommand(ILogger<RequestStopTransactionCommand> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.RequestStopTransaction;

    public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        var response = result.As<RequestStopTransactionResponse>();
        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);

            return Task.FromResult(ExecutionOutcome.Unreadable);
        }

        var failed = response.Status != RequestStartStopStatusEnum.Accepted;
        var info = response.StatusInfo.Describe(response.Status);

        log.LogInformation("(RequestStopTransaction) {mi}: status={status}",
            result.MessageId, info);

        return Task.FromResult(new ExecutionOutcome(failed, info));
    }
}
