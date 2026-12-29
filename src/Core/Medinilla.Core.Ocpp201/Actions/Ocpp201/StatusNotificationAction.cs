using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Actions.Ocpp201;

public sealed class StatusNotificationAction(
    IStatusNotificationService service,
    ILogger<StatusNotificationAction> logger) : IOcppAction
{
    public string ActionName => OcppActionNames.StatusNotification;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var request = call.As<StatusNotificationRequest>();

        try
        {
            var report = new ConnectorStatusReport(
                request.EvseId,
                request.ConnectorId ?? 1,
                Enum.Parse<ConnectorStatus>(request.ConnectorStatus.ToString()),
                request.Timestamp);
            await service.ProcessNotification(clientIdentifier, report);

            return new RpcResult()
            {
                Result = call.CreateResult(new StatusNotificationResponse()),
                ReturnToCS = true
            };
        }
        catch (AggregateRootNotFoundException)
        {
            logger.LogError(
                $"Something weird has happened: Charging Station with ID {clientIdentifier} does not exist on our end.");
            return new RpcResult()
            {
                Error = call.CreateErrorResult<StatusNotificationResponse>(OcppCallError.ErrorCodes.GenericError,
                    $"Client Identifier {clientIdentifier} not found."),
                ReturnToCS = true
            };
        }
    }
}
