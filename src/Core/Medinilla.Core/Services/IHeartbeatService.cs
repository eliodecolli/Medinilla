namespace Medinilla.Core.Services;

public interface IHeartbeatService
{
    Task<DateTime> ProcessHeartbeat(string clientIdentifier);
}
