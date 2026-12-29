using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;

namespace Medinilla.Core.Ocpp16.Actions.Ocpp16;

public sealed class HeartbeatAction(IHeartbeatService service) : IOcppAction
{
    public string ActionName => OcppActionNames.Heartbeat;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        call.As<HeartbeatRequest>();
        var currentTime = await service.ProcessHeartbeat(clientIdentifier);

        return new RpcResult
        {
            Result = call.CreateResult(new HeartbeatResponse { CurrentTime = currentTime }),
            Error = null,
            ReturnToCS = true,
        };
    }
}
