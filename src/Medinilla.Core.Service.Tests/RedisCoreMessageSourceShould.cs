using Medinilla.Core.Service.Communication;
using Medinilla.Core.Service.Interfaces;
using Medinilla.Core.Service.Sequencing;
using Medinilla.Core.Service.Types;
using Medinilla.RealTime.Redis;
using Moq;
using System.Collections.Concurrent;
using System.Text;

namespace Medinilla.Core.Service.Tests;

public class RedisCoreMessageSourceShould : IDisposable
{
    private const string REQUEST_QUEUE = "medinilla.core.request";

    private readonly Mock<IReceiver> _receiverMock = new();
    private readonly CommunicationSettings _settings;
    private readonly string _settingsFile;
    private readonly ConcurrentQueue<ReceivedMessage> _messages = new();
    private readonly List<IReadOnlyList<string>> _orders = [];

    public RedisCoreMessageSourceShould()
    {
        _settingsFile = Path.Combine(Path.GetTempPath(), $"medinilla-settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(_settingsFile, $$"""
        {
          "RequestQueue": "{{REQUEST_QUEUE}}"
        }
        """);
        _settings = CommunicationSettings.FromSettingsFile(_settingsFile);

        _receiverMock
            .Setup(r => r.ReceiveAnyAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .Returns<IReadOnlyList<string>, CancellationToken>((queues, _) =>
            {
                _orders.Add(queues.ToArray());
                return Task.FromResult(_messages.TryDequeue(out var message) ? message : null);
            });
    }

    public void Dispose()
    {
        if (File.Exists(_settingsFile)) File.Delete(_settingsFile);
        GC.SuppressFinalize(this);
    }

    private RedisCoreMessageSource CreateSource() => new(_receiverMock.Object, _settings);

    private void Push(ReceivedMessage message) => _messages.Enqueue(message);

    [Fact]
    public async Task AlternateTheQueueOrderOnEachCall()
    {
        var source = CreateSource();

        Assert.Null(await source.ReceiveAsync(CancellationToken.None));
        Assert.Null(await source.ReceiveAsync(CancellationToken.None));
        Assert.Null(await source.ReceiveAsync(CancellationToken.None));

        Assert.Equal([REQUEST_QUEUE, RedisOcppKeys.ReadyQueue], _orders[0]);
        Assert.Equal([RedisOcppKeys.ReadyQueue, REQUEST_QUEUE], _orders[1]);
        Assert.Equal([REQUEST_QUEUE, RedisOcppKeys.ReadyQueue], _orders[2]);
    }

    [Fact]
    public async Task MapTheReadyQueueToAChargerReadyMessage()
    {
        const string chargerId = "charger-1";
        Push(new ReceivedMessage(RedisOcppKeys.ReadyQueue, Encoding.UTF8.GetBytes(chargerId)));

        var message = await CreateSource().ReceiveAsync(CancellationToken.None);

        var ready = Assert.IsType<ChargerReadyMessage>(message);
        Assert.Equal(chargerId, ready.ChargerId);
    }

    [Fact]
    public async Task MapTheIngressChannelToAnIngressMessage()
    {
        byte[] envelope = [1, 2, 3];
        Push(new ReceivedMessage(REQUEST_QUEUE, envelope));

        var message = await CreateSource().ReceiveAsync(CancellationToken.None);

        var ingress = Assert.IsType<IngressMessage>(message);
        Assert.Equal(envelope, ingress.Envelope);
    }

    [Fact]
    public async Task ReturnNullWhenNothingArrives()
    {
        Assert.Null(await CreateSource().ReceiveAsync(CancellationToken.None));
    }
}
