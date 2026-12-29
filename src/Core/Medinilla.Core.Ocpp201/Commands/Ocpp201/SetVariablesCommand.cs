using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using System.Text;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Commands.Ocpp201;

internal sealed class SetVariablesCommand(ILogger<SetVariablesCommand> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.SetVariables;

    public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        var response = result.As<SetVariablesResponse>();
        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);

            return Task.FromResult(ExecutionOutcome.Unreadable);
        }

        var accepted = 0;
        var rebootRequired = 0;
        var notAccepted = 0;

        var sb = new StringBuilder();

        foreach (var varResp in response.SetVariableResult)
        {
            var evseId = varResp.Component.Evse?.Id;
            var connectorId = varResp.Component.Evse?.ConnectorId;

            switch (varResp.AttributeStatus)
            {
                case SetVariableStatusEnum.Accepted:
                    accepted++;
                    log.LogDebug(
                        "(SetVariables) {mi}: accepted {vname} on {cname}.{cinst} (evse={evseId}, connector={connectorId}, attr={attr})",
                        result.MessageId,
                        varResp.Variable.Name,
                        varResp.Component.Name,
                        varResp.Component.Instance,
                        evseId,
                        connectorId,
                        varResp.AttributeType);
                    break;

                case SetVariableStatusEnum.RebootRequired:
                    rebootRequired++;
                    log.LogInformation(
                        "(SetVariables) {mi}: reboot required for {vname} on {cname}.{cinst} (evse={evseId}, connector={connectorId}, attr={attr})",
                        result.MessageId,
                        varResp.Variable.Name,
                        varResp.Component.Name,
                        varResp.Component.Instance,
                        evseId,
                        connectorId,
                        varResp.AttributeType);
                    break;

                default:
                    notAccepted++;
                    log.LogWarning(
                        "(SetVariables) {mi}: {status} for {vname} on {cname}.{cinst} (evse={evseId}, connector={connectorId}, attr={attr})",
                        result.MessageId,
                        varResp.AttributeStatus,
                        varResp.Variable.Name,
                        varResp.Component.Name,
                        varResp.Component.Instance,
                        evseId,
                        connectorId,
                        varResp.AttributeType);

                    sb.AppendLine($"[{varResp.Component.Name}.{varResp.Component.Instance}.{varResp.Variable.Name}: {varResp.AttributeStatus}]");
                    break;
            }
        }

        log.LogInformation(
            "(SetVariables) {mi}: {ok}/{total} accepted, {rr} reboot-required, {failed} not accepted",
            result.MessageId,
            accepted,
            response.SetVariableResult.Count,
            rebootRequired,
            notAccepted);

        return Task.FromResult(new ExecutionOutcome(
            notAccepted > 0,
            sb.Length > 0 ? sb.ToString() : null));
    }
}
