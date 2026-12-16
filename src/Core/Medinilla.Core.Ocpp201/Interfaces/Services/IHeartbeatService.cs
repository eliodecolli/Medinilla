using Medinilla.Core.Ocpp201.DataTypes.Contracts;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IHeartbeatService
{
    Task<HeartbeatResponse> ProcessHeartbeat(string clientIdentifier);
}
