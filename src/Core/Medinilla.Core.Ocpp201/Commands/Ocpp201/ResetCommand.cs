using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Commands.Ocpp201;

internal sealed class ResetCommand(ILogger<ResetCommand> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.Reset;

    public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        var response = result.As<ResetResponse>();
        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);

            return Task.FromResult(ExecutionOutcome.Unreadable);
        }

        var failed = response.Status != ResetStatusEnum.Accepted;
        var info = response.StatusInfo.Describe(response.Status);

        log.LogInformation("(Reset) {mi}: status={status}", result.MessageId, info);

        return Task.FromResult(new ExecutionOutcome(failed, info));
    }
}
