using Google.Protobuf;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Transport.Redis.Tests.Core;

public sealed class RedisWorkQueueWorkerShould : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(200);

    private readonly SemaphoreSlim _started = new(0);
    private readonly SemaphoreSlim _finish = new(0);
    private readonly Mock<ILogger<RedisWorkQueueWorker>> _logger = new();
    private readonly ServiceProvider _serviceProvider;
    private IngressFrame? _handled;
    private int _received;
    private int _finished;

    public RedisWorkQueueWorkerShould()
    {
        var router = new Mock<IOcppCallRouter>();
        router
            .Setup(r => r.HandleFrameAsync(It.IsAny<IngressFrame>(), It.IsAny<CancellationToken>()))
            .Returns(async (IngressFrame frame, CancellationToken _) =>
            {
                _handled = frame;
                _started.Release();
                await _finish.WaitAsync();
                Interlocked.Increment(ref _finished);
            });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKeyedSingleton(OcppProtocols.Ocpp201, router.Object);
        services.AddScoped<OcppCommsHandler>();
        _serviceProvider = services.BuildServiceProvider();
    }

    public void Dispose() => _serviceProvider.Dispose();

    [Fact]
    public async Task DispatchReceivedEnvelopes()
    {
        using var worker = CreateWorker((attempt, ct) =>
            attempt == 1 ? Task.FromResult<byte[]?>(Frame()) : WaitForCancellationAsync(ct));
        await worker.StartAsync(CancellationToken.None);
        await WaitForStartedAsync(1);

        Assert.Equal("TEST-CHARGER-001", _handled!.ChargerId);
        Assert.Equal("[2,\"req-1\",\"Heartbeat\",{}]"u8.ToArray(), _handled.Payload);

        await FinishAndStopAsync(worker);
    }

    [Fact]
    public async Task StopReceivingWhenEverySlotIsBusy()
    {
        using var worker = CreateWorker((_, _) => Task.FromResult<byte[]?>(Frame()));
        await worker.StartAsync(CancellationToken.None);
        await WaitForStartedAsync(RedisWorkQueueWorker.GateLimit);

        await Task.Delay(QuietPeriod);
        Assert.Equal(RedisWorkQueueWorker.GateLimit, Volatile.Read(ref _received));

        _finish.Release();
        await WaitForStartedAsync(1);
        await Task.Delay(QuietPeriod);
        Assert.Equal(RedisWorkQueueWorker.GateLimit + 1, Volatile.Read(ref _received));

        await FinishAndStopAsync(worker);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(RedisWorkQueueWorker.GateLimit)]
    public async Task WaitForRunningHandlersOnShutdown(int running)
    {
        using var worker = CreateWorker((attempt, ct) =>
            attempt <= running ? Task.FromResult<byte[]?>(Frame()) : WaitForCancellationAsync(ct));
        await worker.StartAsync(CancellationToken.None);
        await WaitForStartedAsync(running);

        var stopping = worker.StopAsync(CancellationToken.None);
        await Task.Delay(QuietPeriod);
        Assert.False(stopping.IsCompleted);

        _finish.Release(running);
        await stopping.WaitAsync(Timeout);
        Assert.Equal(running, Volatile.Read(ref _finished));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepItsSlotsWhenNothingIsReceived(bool receiveFails)
    {
        var emptyReceives = RedisWorkQueueWorker.GateLimit + 1;
        using var worker = CreateWorker((attempt, ct) =>
        {
            if (attempt > emptyReceives)
            {
                return attempt == emptyReceives + 1
                    ? Task.FromResult<byte[]?>(Frame())
                    : WaitForCancellationAsync(ct);
            }

            return receiveFails
                ? Task.FromException<byte[]?>(new InvalidOperationException("receive failed"))
                : Task.FromResult<byte[]?>(null);
        });
        await worker.StartAsync(CancellationToken.None);

        await WaitForStartedAsync(1);

        await FinishAndStopAsync(worker);
    }

    [Fact]
    public async Task DropMalformedEnvelopesWithoutLosingSlots()
    {
        var malformed = RedisWorkQueueWorker.GateLimit + 1;
        using var worker = CreateWorker((attempt, ct) =>
        {
            if (attempt <= malformed)
            {
                return Task.FromResult<byte[]?>([0xFF, 0xFF, 0xFF, 0xFF]);
            }

            return attempt == malformed + 1
                ? Task.FromResult<byte[]?>(Frame())
                : WaitForCancellationAsync(ct);
        });
        await worker.StartAsync(CancellationToken.None);

        await WaitForStartedAsync(1);
        _logger.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<InvalidProtocolBufferException>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Exactly(malformed));

        await FinishAndStopAsync(worker);
    }

    [Fact]
    public async Task ReadFromTheConfiguredWorkQueue()
    {
        const string workQueue = "custom.core.request.queue";
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? receivedQueue = null;
        var receiver = new Mock<IReceiver>();
        receiver
            .Setup(r => r.ReceiveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>(async (queue, ct) =>
            {
                receivedQueue = queue;
                called.TrySetResult();
                await Task.Delay(System.Threading.Timeout.Infinite, ct);
                return null;
            });

        using var worker = new RedisWorkQueueWorker(
            receiver.Object,
            new RedisTransportOptions { WorkQueue = workQueue },
            CreateDispatcher(),
            NullLogger<RedisWorkQueueWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await called.Task.WaitAsync(Timeout);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(workQueue, receivedQueue);
    }

    private RedisWorkQueueWorker CreateWorker(Func<int, CancellationToken, Task<byte[]?>> receive)
    {
        var receiver = new Mock<IReceiver>();
        receiver
            .Setup(r => r.ReceiveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken ct) => receive(Interlocked.Increment(ref _received), ct));

        return new RedisWorkQueueWorker(
            receiver.Object,
            new RedisTransportOptions(),
            CreateDispatcher(),
            _logger.Object);
    }

    private CoreMessageDispatcher CreateDispatcher() =>
        new(_serviceProvider, NullLogger<CoreMessageDispatcher>.Instance);

    private async Task WaitForStartedAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            Assert.True(await _started.WaitAsync(Timeout), $"Only {i} of {count} handlers started.");
        }
    }

    private async Task FinishAndStopAsync(RedisWorkQueueWorker worker)
    {
        var stopping = worker.StopAsync(CancellationToken.None);
        _finish.Release(RedisWorkQueueWorker.GateLimit * 2);
        await stopping.WaitAsync(Timeout);
    }

    private static async Task<byte[]?> WaitForCancellationAsync(CancellationToken ct)
    {
        await Task.Delay(System.Threading.Timeout.Infinite, ct);
        return null;
    }

    private static byte[] Frame() => new QueuedMessageRequest
    {
        ClientIdentifier = "TEST-CHARGER-001",
        RoutingKey = "medinilla.ws.deadbeef.response",
        Payload = new Medinilla.Transport.Redis.Comms.Comms
        {
            MessageType = CommsMessageType.OcppFrame,
            ClientIdentifier = "TEST-CHARGER-001",
            ConnectionIdentifier = "connection-1",
            Payload = ByteString.CopyFromUtf8("[2,\"req-1\",\"Heartbeat\",{}]"),
            Protocol = OcppProtocols.Ocpp201,
        },
    }.ToByteArray();
}
