using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Core;
using Moq;

namespace Medinilla.Transport.Redis.Tests.Core;

public class RedisCoreMessageSourceShould
{
    private const string WORK_QUEUE = "medinilla.core.request";

    private readonly Mock<IReceiver> _receiverMock = new();
    private readonly RedisTransportOptions _options = new() { WorkQueue = WORK_QUEUE };

    public RedisCoreMessageSourceShould()
    {
        _receiverMock
            .Setup(r => r.ReceiveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);
    }

    private RedisCoreMessageSource CreateSource() => new(_receiverMock.Object, _options);

    [Fact]
    public async Task ReadFromTheWorkQueueAndReturnAWorkQueueMessage()
    {
        byte[] envelope = [1, 2, 3];
        _receiverMock
            .Setup(r => r.ReceiveAsync(WORK_QUEUE, It.IsAny<CancellationToken>()))
            .ReturnsAsync(envelope);

        var message = await CreateSource().ReceiveAsync(CancellationToken.None);

        var work = Assert.IsType<WorkQueueMessage>(message);
        Assert.Equal(envelope, work.Envelope);
        _receiverMock.Verify(
            r => r.ReceiveAsync(WORK_QUEUE, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReturnNullWhenNothingArrives()
    {
        Assert.Null(await CreateSource().ReceiveAsync(CancellationToken.None));
        _receiverMock.Verify(
            r => r.ReceiveAsync(WORK_QUEUE, It.IsAny<CancellationToken>()), Times.Once);
    }
}
