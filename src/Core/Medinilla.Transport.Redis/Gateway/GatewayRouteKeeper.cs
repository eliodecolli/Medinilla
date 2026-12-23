using Medinilla.Core.Abstractions.Sequencing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Medinilla.Transport.Redis.Gateway;

internal sealed class GatewayRouteKeeper(
    IChargerRouteTable routeTable,
    TimeProvider timeProvider,
    ILogger<GatewayRouteKeeper> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<(string ChargerId, string ConnectionId), ChargerRoute> _routes = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken);
        await _started.Task.WaitAsync(cancellationToken);
    }

    public void Track(string chargerId, ChargerRoute route)
    {
        _routes[(chargerId, route.ConnectionId)] = route;
    }

    public void Untrack(string chargerId, string connectionId)
    {
        _routes.TryRemove((chargerId, connectionId), out _);
    }

    public void Untrack(string chargerId, ChargerRoute route)
        => Untrack(chargerId, route.ConnectionId);

    internal async Task RefreshTrackedRoutesAsync(CancellationToken ct = default)
    {
        foreach (var entry in _routes)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await routeTable.RefreshAsync(entry.Key.ChargerId, entry.Value, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Failed to refresh route for charger {ChargerId} connection {ConnectionId}",
                    entry.Key.ChargerId,
                    entry.Key.ConnectionId);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(OcppSequencing.RouteRefreshInterval, timeProvider);

        try
        {
            var tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
            _started.TrySetResult();

            while (await tick)
            {
                await RefreshTrackedRoutesAsync(stoppingToken);
                tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
