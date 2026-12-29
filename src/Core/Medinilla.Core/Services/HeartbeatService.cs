namespace Medinilla.Core.Services;

public sealed class HeartbeatService(TimeProvider timeProvider) : IHeartbeatService
{
    public Task<DateTime> ProcessHeartbeat(string clientIdentifier) =>
        Task.FromResult(timeProvider.GetUtcNow().UtcDateTime);
}
