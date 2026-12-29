using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Medinilla.Transport.Redis.Tests.Gateway;

public class GatewayRouteKeeperShould
{
    private const string CHARGER = "CHARGER-A";
    private const string OTHER_CHARGER = "CHARGER-B";
    private static readonly ChargerRoute Route = new("reply", "conn-1", "ocpp2.0.1");
    private static readonly ChargerRoute OtherRoute = new("reply", "conn-2", "ocpp2.0.1");

    private readonly Mock<IChargerRouteTable> _routeTableMock = new();
    private readonly Mock<ILogger<GatewayRouteKeeper>> _loggerMock = new();
    private readonly FakeTimeProvider _timeProvider = new();

    private GatewayRouteKeeper CreateKeeper() =>
        new(_routeTableMock.Object, _timeProvider, _loggerMock.Object);

    [Fact]
    public async Task RefreshTrackedRoutesAfterTheIntervalAndNotUntrackedOnes()
    {
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _routeTableMock
            .Setup(t => t.RefreshAsync(CHARGER, Route, It.IsAny<CancellationToken>()))
            .Callback(() => refreshed.TrySetResult())
            .Returns(Task.CompletedTask);
        _routeTableMock
            .Setup(t => t.RefreshAsync(OTHER_CHARGER, OtherRoute, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var keeper = CreateKeeper();
        keeper.Track(CHARGER, Route);
        keeper.Track(OTHER_CHARGER, OtherRoute);
        keeper.Untrack(OTHER_CHARGER, OtherRoute.ConnectionId);

        await keeper.StartAsync(CancellationToken.None);
        _timeProvider.Advance(OcppSequencing.RouteRefreshInterval);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await keeper.StopAsync(CancellationToken.None);

        _routeTableMock.Verify(
            t => t.RefreshAsync(CHARGER, Route, It.IsAny<CancellationToken>()), Times.Once);
        _routeTableMock.Verify(
            t => t.RefreshAsync(OTHER_CHARGER, OtherRoute, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LogAndContinueWhenRefreshingOneRouteFails()
    {
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _routeTableMock
            .Setup(t => t.RefreshAsync(CHARGER, Route, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        _routeTableMock
            .Setup(t => t.RefreshAsync(OTHER_CHARGER, OtherRoute, It.IsAny<CancellationToken>()))
            .Callback(() => refreshed.TrySetResult())
            .Returns(Task.CompletedTask);

        var keeper = CreateKeeper();
        keeper.Track(CHARGER, Route);
        keeper.Track(OTHER_CHARGER, OtherRoute);

        await keeper.StartAsync(CancellationToken.None);
        _timeProvider.Advance(OcppSequencing.RouteRefreshInterval);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await keeper.StopAsync(CancellationToken.None);

        _routeTableMock.Verify(
            t => t.RefreshAsync(OTHER_CHARGER, OtherRoute, It.IsAny<CancellationToken>()), Times.Once);
        _loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }
}
