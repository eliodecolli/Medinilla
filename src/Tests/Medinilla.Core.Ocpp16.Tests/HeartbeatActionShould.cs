using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.Actions.Ocpp16;
using Medinilla.Core.Services;
using Moq;

namespace Medinilla.Core.Ocpp16.Tests;

public class HeartbeatActionShould
{
    [Fact]
    public async Task ReturnTheCurrentTimeMatchingTheSchema()
    {
        var time = new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc);
        var service = new Mock<IHeartbeatService>();
        service.Setup(s => s.ProcessHeartbeat("station-1")).ReturnsAsync(time);
        var call = new OcppCallRequest("message-1", OcppActionNames.Heartbeat, "{}");

        var result = await new HeartbeatAction(service.Object).Execute(call, "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var root = ResponseSchemaAssertions.AssertMatches("HeartbeatResponse", result.Result.Payload);
        Assert.Equal("2026-01-02T15:00:00Z", root.GetProperty("currentTime").GetString());
        service.Verify(s => s.ProcessHeartbeat("station-1"), Times.Once);
    }
}
