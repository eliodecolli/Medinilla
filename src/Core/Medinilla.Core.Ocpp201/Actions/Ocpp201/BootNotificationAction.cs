using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Actions.Ocpp201;

public sealed class BootNotificationAction(
    IChargingStationBootingService service,
    ILogger<BootNotificationAction> _logger,
    TimeProvider timeProvider) : IOcppAction
{
    public string ActionName => OcppActionNames.BootNotification;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var notification = call.As<BootNotificationRequest>();
        _logger.LogInformation("Received boot notification {0} from {3}. Vendor: {1} Model: {2}",
            notification.Reason,
            notification.ChargingStation is not null ? notification.ChargingStation.VendorName : "UNDEFINED",
            notification.ChargingStation is not null ? notification.ChargingStation.Model : "UNDEFINED",
            clientIdentifier);

        try
        {
            var boot = new ChargerBoot(
                Enum.GetName(notification.Reason) ?? "UnkownReason",
                notification.ChargingStation.VendorName,
                notification.ChargingStation.Model,
                notification.ChargingStation.SerialNumber,
                notification.ChargingStation.FirmwareVersion);
            var bootupResult = await service.ProcessBootup(clientIdentifier, boot);
            if (bootupResult == BootupResult.Rejected)
            {
                return RejectedResponse(call, timeProvider);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError($"[{clientIdentifier}]: Error while processing BootNotification request: {ex}");
            return RejectedResponse(call, timeProvider);
        }

        return new RpcResult()
        {
            Result = call.CreateResult(new BootNotificationResponse(ChargerBootDefaults.IntervalSeconds, RegistrationStatusEnum.Accepted, new StatusInfo()
            {
                ReasonCode = BootReasonCode.BootOk.Code,
                AdditionalInfo = BootReasonCode.BootOk.Detail,
            }, timeProvider.GetUtcNow().UtcDateTime)),
            Error = null,
            ReturnToCS = true
        };
    }

    private static RpcResult RejectedResponse(OcppCallRequest call, TimeProvider timeProvider) => new()
    {
        Result = call.CreateResult(new BootNotificationResponse(ChargerBootDefaults.IntervalSeconds, RegistrationStatusEnum.Rejected, new StatusInfo()
        {
            ReasonCode = BootReasonCode.BootError.Code,
            AdditionalInfo = BootReasonCode.BootError.Detail,
        }, timeProvider.GetUtcNow().UtcDateTime)),
        Error = null,
        ReturnToCS = true,
    };
}
