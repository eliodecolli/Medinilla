using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Transport.InProcess.Tests;

public class InMemoryEventChannelShould
{
    [Fact]
    public async Task PublishThenReadReturnsThePayload()
    {
        var channel = new InMemoryEventChannel(NullLogger<InMemoryEventChannel>.Instance);
        var httpEvent = new MedinillaHttpEvent
        {
            EventId = "event-1",
            EventType = WebhookEventTypes.ChargerBootup,
            EventData = ByteString.CopyFrom([1, 2, 3]),
        };

        await channel.PublishAsync(httpEvent);
        var entries = await channel.ReadAsync(10);

        var entry = Assert.Single(entries);
        Assert.False(string.IsNullOrWhiteSpace(entry.Id));
        Assert.Equal(httpEvent.ToByteArray(), entry.Payload);
        var parsed = MedinillaHttpEvent.Parser.ParseFrom(entry.Payload);
        Assert.Equal(httpEvent.EventId, parsed.EventId);
        Assert.Equal(httpEvent.EventType, parsed.EventType);
        Assert.Equal(httpEvent.EventData, parsed.EventData);

        await channel.AcknowledgeAsync(entry.Id);
        Assert.Empty(await channel.ReadAsync(10));
    }

    [Fact]
    public async Task ReadWhenEmptyReturnsAnEmptyListImmediately()
    {
        var channel = new InMemoryEventChannel(NullLogger<InMemoryEventChannel>.Instance);

        var read = channel.ReadAsync(10);

        Assert.True(read.IsCompleted);
        Assert.Empty(await read.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task PublishWhenFullDropsTheWriteWithoutThrowing()
    {
        var logger = new Mock<ILogger<InMemoryEventChannel>>();
        var channel = new InMemoryEventChannel(logger.Object);
        var httpEvent = new MedinillaHttpEvent
        {
            EventId = "event-1",
            EventType = WebhookEventTypes.ChargerBootup,
        };

        for (var i = 0; i < 10_000; i++)
        {
            await channel.PublishAsync(httpEvent);
        }

        await channel.PublishAsync(httpEvent);

        var entries = await channel.ReadAsync(10_001);
        Assert.Equal(10_000, entries.Count);
        logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((_, _) => true),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }
}
