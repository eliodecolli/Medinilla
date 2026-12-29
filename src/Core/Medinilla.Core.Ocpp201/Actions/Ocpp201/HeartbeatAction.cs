using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Actions.Ocpp201;

internal class HeartbeatAction(IHeartbeatService service) : IOcppAction
{
    public string ActionName => OcppActionNames.Heartbeat;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var currentTime = await service.ProcessHeartbeat(clientIdentifier);
        var response = new HeartbeatResponse(currentTime);

        return new RpcResult()
        {
            Result = call.CreateResult(response),
            Error = null,
            ReturnToCS = true
        };
    }
}
