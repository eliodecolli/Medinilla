using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Actions.Ocpp201;

public sealed class SecurityEventNotificationAction(ISecurityEventNotificationService service) : IOcppAction
{
    public string ActionName => OcppActionNames.SecurityEventNotification;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var notification = call.As<SecurityEventNotificationRequest>();
        await service.ProcessNotification(clientIdentifier, notification);

        return new RpcResult()
        {
            Result = call.CreateResult(new SecurityEventNotificationResponse()),
            Error = null,
            ReturnToCS = true
        };
    }
}
