using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Commands.Ocpp16;

public sealed class ClearCacheCommand(ILogger<ClearCacheCommand> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.ClearCache;

    public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        var response = result.As<ClearCacheResponse>();
        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);
            return Task.FromResult(ExecutionOutcome.Unreadable);
        }

        var failed = response.Status != ClearCacheStatusEnum.Accepted;
        var info = response.Status.ToString();

        log.LogInformation("(ClearCache) {mi}: status={status}", result.MessageId, info);

        return Task.FromResult(new ExecutionOutcome(failed, info));
    }
}
