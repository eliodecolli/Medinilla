using Medinilla.Core.Services;

namespace Medinilla.Core.Tests;

public class HeartbeatServiceShould
{
    [Fact]
    public async Task ReportTheCurrentTimeInUtc()
    {
        var timeProvider = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 2, 15, 0, 0, TimeSpan.Zero));

        var response = await new HeartbeatService(timeProvider).ProcessHeartbeat("station-1");

        Assert.Equal(new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc), response);
        Assert.Equal(DateTimeKind.Utc, response.Kind);
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
