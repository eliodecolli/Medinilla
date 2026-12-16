using Medinilla.RealTime;
using Medinilla.WebApi.Interfaces;

namespace Medinilla.Core.WebApi.Services;

// Boots the per-instance delivery channel drain with the host. The channel name comes
// from IInstanceIdentifier since IHostedService.StartAsync is parameterless.
internal sealed class SubscriptionReceiverHostedService(
    ISubscriptionReceiver receiver,
    IInstanceIdentifier instance) : IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        receiver.Start(instance.RoutingKey);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
        => receiver.DisposeAsync().AsTask();
}
