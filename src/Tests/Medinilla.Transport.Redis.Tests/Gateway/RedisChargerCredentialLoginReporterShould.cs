using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Gateway;

namespace Medinilla.Transport.Redis.Tests.Gateway;

public class RedisChargerCredentialLoginReporterShould
{
    private const string CHARGER = "station-1";
    private const string ROUTING_KEY = "medinilla.ws.test.response";

    [Fact]
    public async Task PublishAKeyLoginReportOnTheWorkQueue()
    {
        var publisher = new FakePublisher();
        var reporter = new RedisChargerCredentialLoginReporter(
            publisher,
            new FixedInstanceIdentifier(ROUTING_KEY),
            new RedisTransportOptions());

        await reporter.ReportPendingKeyLoginAsync(CHARGER, 3, CancellationToken.None);

        var sent = Assert.Single(publisher.Sent);
        Assert.Equal(new RedisTransportOptions().WorkQueue, sent.Channel);
        var envelope = QueuedMessageRequest.Parser.ParseFrom(sent.Payload);
        Assert.Equal(CHARGER, envelope.ClientIdentifier);
        Assert.Equal(ROUTING_KEY, envelope.RoutingKey);
        Assert.Equal(3, envelope.KeyLoginReport.KeyVersion);
        Assert.Null(envelope.CredentialRequest);
    }

    private sealed class FakePublisher : Medinilla.Transport.Redis.Messaging.IMessagePublisher
    {
        public List<(string Channel, byte[] Payload)> Sent { get; } = [];

        public Task PublishAsync(string channel, byte[] payload, CancellationToken ct = default)
        {
            Sent.Add((channel, payload));
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FixedInstanceIdentifier(string routingKey) : IInstanceIdentifier
    {
        public string InstanceId { get; } = "test";
        public string RoutingKey { get; } = routingKey;
    }
}
