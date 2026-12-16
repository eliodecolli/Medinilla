using Google.Protobuf;
using Medinilla.Core.Abstractions.Events;
using Medinilla.RealTime.Redis;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Tests.Core;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Tests.Events;

public class RedisChargerEventFeedShould
{
    private sealed record Fixture(
        ServiceProvider Provider,
        AsyncServiceScope Scope,
        IChargerEventPublisher Publisher,
        IChargerEventFeed Feed,
        string Stream,
        string Group);

    private static Fixture? CreateFixture()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        if (string.IsNullOrWhiteSpace(redisUri))
        {
            return null;
        }

        var stream = $"medinilla:test:events:{Guid.NewGuid():N}";
        var group = $"medinilla-test-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRedisTransport(o =>
            {
                o.Uri = redisUri;
                o.Events.Stream = stream;
                o.Events.ConsumerGroup = group;
                o.Events.PayloadField = WebhookEventTransport.PayloadField;
                o.Events.ConsumerName = null;
            })
            .ForEventPublisher()
            .ForEventConsumer();

        var provider = services.BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        return new Fixture(
            provider,
            scope,
            scope.ServiceProvider.GetRequiredService<IChargerEventPublisher>(),
            scope.ServiceProvider.GetRequiredService<IChargerEventFeed>(),
            stream,
            group);
    }

    private static async Task DisposeAsync(Fixture fixture)
    {
        try
        {
            var db = fixture.Provider
                .GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ProducerConnectionMultiplexer)
                .GetDatabase();
            await db.KeyDeleteAsync(fixture.Stream);
        }
        finally
        {
            await fixture.Scope.DisposeAsync();
            await fixture.Provider.DisposeAsync();
        }
    }

    private static MedinillaHttpEvent NewEvent()
        => new()
        {
            EventId = $"event-{Guid.NewGuid():N}",
            EventType = WebhookEventTypes.ChargerBootup,
            EventData = Google.Protobuf.ByteString.CopyFromUtf8("{}"),
        };

    [Fact]
    public async Task ReturnThePayloadPublishedByTheEventPublisher()
    {
        var fixture = CreateFixture();
        if (fixture is null) return;

        try
        {
            var httpEvent = NewEvent();
            await fixture.Publisher.PublishAsync(httpEvent);

            var entries = await fixture.Feed.ReadAsync(10);

            var entry = Assert.Single(entries);
            Assert.Equal(httpEvent.ToByteArray(), entry.Payload);
        }
        finally
        {
            await DisposeAsync(fixture);
        }
    }

    [Fact]
    public async Task NotReturnAnAcknowledgedEntryAgainToTheSameGroup()
    {
        var fixture = CreateFixture();
        if (fixture is null) return;

        try
        {
            await fixture.Publisher.PublishAsync(NewEvent());

            var first = await fixture.Feed.ReadAsync(10);
            var entry = Assert.Single(first);
            await fixture.Feed.AcknowledgeAsync(entry.Id);

            var second = await fixture.Feed.ReadAsync(10);

            Assert.Empty(second);
        }
        finally
        {
            await DisposeAsync(fixture);
        }
    }

    [Fact]
    public async Task ReturnAnEmptyPayloadWhenThePayloadFieldIsMissing()
    {
        var fixture = CreateFixture();
        if (fixture is null) return;

        try
        {
            var db = fixture.Provider
                .GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ProducerConnectionMultiplexer)
                .GetDatabase();
            await db.StreamAddAsync(fixture.Stream, "other", "value");

            var entries = await fixture.Feed.ReadAsync(10);

            var entry = Assert.Single(entries);
            Assert.Empty(entry.Payload);
        }
        finally
        {
            await DisposeAsync(fixture);
        }
    }
}
