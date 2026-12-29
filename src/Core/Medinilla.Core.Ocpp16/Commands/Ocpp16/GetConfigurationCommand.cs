using System.Text.Json;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Commands.Ocpp16;

public sealed class GetConfigurationCommand(
    ILogger<GetConfigurationCommand> log,
    IOcpp16ConfigurationStore store) : IOcppChargerCommand
{
    public string Action => OcppActionNames.GetConfiguration;

    public async Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        GetConfigurationResponse? response;
        try
        {
            response = result.As<GetConfigurationResponse>();
        }
        catch (JsonException)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);
            return ExecutionOutcome.Unreadable;
        }

        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);
            return ExecutionOutcome.Unreadable;
        }

        var summary = await store.ApplyGetConfigurationReplyAsync(clientIdentifier, response);
        log.LogInformation(
            "(GetConfiguration) {mi}: stored=[{stored}] removed=[{removed}]",
            result.MessageId,
            string.Join(",", summary.StoredKeys),
            string.Join(",", summary.RemovedKeys));

        return new ExecutionOutcome(false, null);
    }
}
