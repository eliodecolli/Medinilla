using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;

namespace Medinilla.Core.Ocpp201.v1.Services;

public sealed class HeartbeatService : IHeartbeatService
{
    public Task<HeartbeatResponse> ProcessHeartbeat(string clientIdentifier) =>
        Task.FromResult(new HeartbeatResponse());
}
