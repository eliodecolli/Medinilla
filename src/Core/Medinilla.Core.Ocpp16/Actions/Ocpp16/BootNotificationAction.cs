using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Actions.Ocpp16;

public sealed class BootNotificationAction(
    IChargingStationBootingService service,
    IOcpp16ConfigurationStore configurationStore,
    ILogger<BootNotificationAction> logger,
    TimeProvider timeProvider) : IOcppAction
{
    public string ActionName => OcppActionNames.BootNotification;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var notification = call.As<BootNotificationRequest>();
        logger.LogInformation(
            "Received boot notification from {ClientIdentifier}. Vendor: {Vendor} Model: {Model}",
            clientIdentifier,
            notification.ChargePointVendor,
            notification.ChargePointModel);

        try
        {
            var boot = new ChargerBoot(
                Reason: null,
                notification.ChargePointVendor,
                notification.ChargePointModel,
                string.IsNullOrEmpty(notification.ChargePointSerialNumber)
                    ? notification.ChargeBoxSerialNumber
                    : notification.ChargePointSerialNumber,
                notification.FirmwareVersion);
            var bootupResult = await service.ProcessBootup(clientIdentifier, boot);
            if (bootupResult == BootupResult.Rejected)
            {
                return RejectedResponse(call, timeProvider);
            }

            await ClearRebootRequiredAsync(clientIdentifier);

            return new RpcResult
            {
                Result = call.CreateResult(new BootNotificationResponse
                {
                    Status = RegistrationStatusEnum.Accepted,
                    CurrentTime = timeProvider.GetUtcNow().UtcDateTime,
                    Interval = ChargerBootDefaults.IntervalSeconds,
                }),
                Error = null,
                ReturnToCS = true,
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[{ClientIdentifier}]: Error while processing BootNotification request", clientIdentifier);
            return RejectedResponse(call, timeProvider);
        }
    }

    // Bookkeeping only: a failure here must not refuse the boot.
    private async Task ClearRebootRequiredAsync(string clientIdentifier)
    {
        try
        {
            await configurationStore.ClearRebootRequiredAsync(clientIdentifier);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[{ClientIdentifier}]: Could not clear the reboot-required settings", clientIdentifier);
        }
    }

    private static RpcResult RejectedResponse(OcppCallRequest call, TimeProvider timeProvider) => new()
    {
        Result = call.CreateResult(new BootNotificationResponse
        {
            Status = RegistrationStatusEnum.Rejected,
            CurrentTime = timeProvider.GetUtcNow().UtcDateTime,
            Interval = ChargerBootDefaults.IntervalSeconds,
        }),
        Error = null,
        ReturnToCS = true,
    };
}
