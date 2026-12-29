using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Commands.Ocpp201;

internal sealed class GetVariablesCommand(ILogger<GetVariablesCommand> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.GetVariables;

    public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        var variables = result.As<GetVariablesResponse>();
        if (variables is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);

            return Task.FromResult(ExecutionOutcome.Unreadable);
        }

        var accepted = 0;
        var unknown = 0;
        var rejected = 0;
        var unrecognized = 0;

        var sb = new StringBuilder();

        foreach (var v in variables.GetVariableResult ?? Enumerable.Empty<GetVariableResult>())
        {
            var evseId = v.Component.Evse?.Id;
            var connectorId = v.Component.Evse?.ConnectorId;

            switch (v.AttributeStatus)
            {
                case GetVariableStatusEnum.Accepted:
                    accepted++;
                    log.LogDebug(
                        "(GetVariables) {mi}: {vname} on {cname}.{cinst} (evse={evseId}, connector={connectorId}, attr={attr}) = {val}",
                        result.MessageId,
                        v.Variable.Name,
                        v.Component.Name,
                        v.Component.Instance,
                        evseId,
                        connectorId,
                        v.AttributeType,
                        v.AttributeValue);
                    break;

                case GetVariableStatusEnum.UnknownComponent:
                case GetVariableStatusEnum.UnknownVariable:
                    unknown++;
                    log.LogWarning(
                        "(GetVariables) {mi}: {status} for {vname} on {cname}.{cinst} (evse={evseId}, connector={connectorId}, attr={attr})",
                        result.MessageId,
                        v.AttributeStatus,
                        v.Variable.Name,
                        v.Component.Name,
                        v.Component.Instance,
                        evseId,
                        connectorId,
                        v.AttributeType);

                    sb.AppendLine($"[{v.Component.Name}.{v.Component.Instance}.{v.Variable.Name}: {v.AttributeStatus}]");
                    break;

                case GetVariableStatusEnum.Unknown:
                    unrecognized++;
                    log.LogWarning(
                        "(GetVariables) {mi}: unrecognized attributeStatus for {vname} on {cname}.{cinst} (evse={evseId}, connector={connectorId}, attr={attr})",
                        result.MessageId,
                        v.Variable.Name,
                        v.Component.Name,
                        v.Component.Instance,
                        evseId,
                        connectorId,
                        v.AttributeType);

                    sb.AppendLine($"[{v.Component.Name}.{v.Component.Instance}.{v.Variable.Name}: {v.AttributeStatus}]");
                    break;

                default:
                    rejected++;
                    log.LogWarning(
                        "(GetVariables) {mi}: {status} for {vname} on {cname}.{cinst} (evse={evseId}, connector={connectorId}, attr={attr})",
                        result.MessageId,
                        v.AttributeStatus,
                        v.Variable.Name,
                        v.Component.Name,
                        v.Component.Instance,
                        evseId,
                        connectorId,
                        v.AttributeType);

                    sb.AppendLine($"[{v.Component.Name}.{v.Component.Instance}.{v.Variable.Name}: {v.AttributeStatus}]");
                    break;
            }
        }

        var total = variables.GetVariableResult?.Count ?? 0;
        log.LogInformation(
            "(GetVariables) {mi}: {ok}/{total} returned, {nf} not-found, {unrec} unrecognized, {rej} rejected",
            result.MessageId,
            accepted,
            total,
            unknown,
            unrecognized,
            rejected);

        if (unrecognized > 0)
        {
            log.LogWarning(
                "(GetVariables) {mi}: {n} items had an attributeStatus outside the OCPP 2.0.1 spec. Raw payload: {payload}",
                result.MessageId,
                unrecognized,
                result.Payload);
        }

        return Task.FromResult(new ExecutionOutcome(
            rejected + unknown + unrecognized > 0,
            sb.Length > 0 ? sb.ToString() : null));
    }
}
