using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Ocpp201.Actions.Ocpp201;

internal class HeartbeatAction(IHeartbeatService service) : IOcppAction
{
    public string ActionName => OcppActionNames.Heartbeat;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var response = await service.ProcessHeartbeat(clientIdentifier);

        return new RpcResult()
        {
            Result = call.CreateResult(response),
            Error = null,
            ReturnToCS = true
        };
    }
}
