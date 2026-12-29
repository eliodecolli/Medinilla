using System.Text.Json;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Commands.Ocpp16;

public sealed class ChangeConfigurationCommand(
    ILogger<ChangeConfigurationCommand> log,
    IOcpp16ConfigurationStore store,
    IChargerCredentialRotationService rotations) : IOcppChargerCommand
{
    public string Action => OcppActionNames.ChangeConfiguration;

    public bool HidesErrorText => true;

    public async Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        ChangeConfigurationResponse? response;
        try
        {
            response = result.As<ChangeConfigurationResponse>();
        }
        catch (JsonException)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);
            await store.ApplyChangeConfigurationReplyAsync(
                clientIdentifier,
                result.MessageId,
                ChangeConfigurationStatusEnum.Unknown);
            return ExecutionOutcome.Unreadable;
        }

        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);
            await store.ApplyChangeConfigurationReplyAsync(
                clientIdentifier,
                result.MessageId,
                ChangeConfigurationStatusEnum.Unknown);
            return ExecutionOutcome.Unreadable;
        }

        var applied = await store.ApplyChangeConfigurationReplyAsync(
            clientIdentifier,
            result.MessageId,
            response.Status);
        if (!applied.PendingFound)
        {
            switch (response.Status)
            {
                case ChangeConfigurationStatusEnum.Accepted:
                    await rotations.AcceptRotationAsync(clientIdentifier, result.MessageId);
                    break;
                case ChangeConfigurationStatusEnum.Rejected:
                case ChangeConfigurationStatusEnum.NotSupported:
                    await rotations.RejectRotationAsync(clientIdentifier, result.MessageId);
                    break;
            }
        }

        var failed = response.Status is not (
            ChangeConfigurationStatusEnum.Accepted or ChangeConfigurationStatusEnum.RebootRequired);
        var info = response.Status.ToString();

        log.LogInformation(
            "(ChangeConfiguration) {mi}: key={key} status={status}",
            result.MessageId,
            applied.Key ?? "(unknown)",
            info);

        return new ExecutionOutcome(failed, info);
    }

    public Task HandleError(string clientIdentifier, OcppCallError error) =>
        store.ApplyChangeConfigurationReplyAsync(
            clientIdentifier,
            error.MessageId,
            ChangeConfigurationStatusEnum.Unknown);
}
