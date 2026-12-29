using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Actions.Ocpp16;

public sealed class StatusNotificationAction(
    IStatusNotificationService service,
    ILogger<StatusNotificationAction> logger,
    TimeProvider timeProvider) : IOcppAction
{
    public string ActionName => OcppActionNames.StatusNotification;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var request = call.As<StatusNotificationRequest>();

        try
        {
            var report = new ConnectorStatusReport(
                EvseId: null,
                request.ConnectorId,
                Enum.Parse<ConnectorStatus>(request.Status.ToString()),
                request.Timestamp ?? timeProvider.GetUtcNow().UtcDateTime,
                ErrorCode: request.ErrorCode == ChargePointErrorCodeEnum.NoError
                    ? null
                    : request.ErrorCode.ToString(),
                VendorErrorCode: request.VendorErrorCode,
                VendorId: request.VendorId,
                Info: request.Info);
            await service.ProcessNotification(clientIdentifier, report);

            return new RpcResult
            {
                Result = call.CreateResult(new StatusNotificationResponse()),
                Error = null,
                ReturnToCS = true,
            };
        }
        catch (AggregateRootNotFoundException)
        {
            logger.LogError(
                "Charging Station with ID {ClientIdentifier} does not exist on our end.",
                clientIdentifier);
            return new RpcResult
            {
                Error = call.CreateErrorResult<StatusNotificationResponse>(
                    OcppCallError.ErrorCodes.GenericError,
                    $"Client Identifier {clientIdentifier} not found."),
                Result = null,
                ReturnToCS = true,
            };
        }
    }
}
