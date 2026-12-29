using Medinilla.Core.Abstractions;
using Medinilla.Core.Ocpp201.v1.Services;

namespace Medinilla.Core.Ocpp201.Tests;

public class HeartbeatServiceShould
{
    [Fact]
    public async Task ReportTheCurrentTimeInUtc()
    {
        var timeProvider = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 2, 15, 0, 0, TimeSpan.Zero));

        var response = await new HeartbeatService(timeProvider).ProcessHeartbeat("station-1");

        Assert.Contains("\"currentTime\":\"2026-01-02T15:00:00Z\"", OcppPayloadSerializer.SerializePayload(response));
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
