using Medinilla.Core.Abstractions.Transport;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Transport.Redis.Tests.Gateway;

public class RedisDeliveryWorkerShould
{
    private const string ROUTING_KEY = "medinilla.ws.deadbeef.response";

    [Fact]
    public async Task SurviveAReadErrorAndKeepReading()
    {
        var receiverMock = new Mock<IReceiver>();
        var instanceMock = new Mock<IInstanceIdentifier>();
        instanceMock.Setup(i => i.RoutingKey).Returns(ROUTING_KEY);

        var calls = 0;
        receiverMock
            .Setup(r => r.ReceiveAsync(ROUTING_KEY, It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>(async (_, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new InvalidOperationException("boom");
                }

                await Task.Delay(1, ct);
                return (byte[]?)null;
            });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisTransport().ForGateway();
        services.AddSingleton(receiverMock.Object);
        services.AddSingleton<IInstanceIdentifier>(instanceMock.Object);
        services.AddSingleton(Mock.Of<IChargerConnections>());

        await using var provider = services.BuildServiceProvider();
        var worker = new RedisDeliveryWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            instanceMock.Object,
            NullLogger<RedisDeliveryWorker>.Instance,
            TimeSpan.FromMilliseconds(10));

        await worker.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref calls) < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(Volatile.Read(ref calls) >= 2);
        Assert.NotNull(worker.ExecuteTask);
        Assert.False(worker.ExecuteTask.IsFaulted);

        await worker.StopAsync(CancellationToken.None);

        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
    }
}
