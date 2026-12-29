using Medinilla.Core.Abstractions.Security;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Credentials;
using Moq;

namespace Medinilla.Transport.Redis.Tests.Core;

public class RedisChargerCredentialNotifierShould
{
    private const string CHARGER = "station-1";
    private static readonly ChargerCredentialRecord Revoked = new(2, true, [], [], 0);

    [Fact]
    public async Task WriteTheCacheBeforeBroadcastingTheDisconnect()
    {
        var events = new List<string>();
        var cache = new Mock<IChargerCredentialCacheWriter>();
        cache
            .Setup(c => c.WriteAsync(CHARGER, Revoked, It.IsAny<CancellationToken>()))
            .Callback(() => events.Add("cache"))
            .Returns(Task.CompletedTask);
        var broadcaster = new Mock<ICredentialDisconnectBroadcaster>();
        broadcaster
            .Setup(b => b.PublishAsync(CHARGER, true, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback(() => events.Add("broadcast"))
            .Returns(Task.CompletedTask);
        var notifier = new RedisChargerCredentialNotifier(cache.Object, broadcaster.Object);

        await notifier.ChangedAsync(CHARGER, Revoked, disconnect: false, CancellationToken.None);

        Assert.Equal(["cache"], events);
        broadcaster.VerifyNoOtherCalls();

        events.Clear();
        await notifier.ChangedAsync(CHARGER, Revoked, disconnect: true, CancellationToken.None);

        Assert.Equal(["cache", "broadcast"], events);
        broadcaster.Verify(
            b => b.PublishAsync(CHARGER, true, 2, It.IsAny<CancellationToken>()), Times.Once);
    }
}
