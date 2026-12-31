using Medinilla.Core.Abstractions.Events;
using Medinilla.Transport.Redis.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Events;

internal sealed class RedisChargerEventFeed : IChargerEventFeed
{
    private readonly IDatabase _database;
    private readonly string _stream;
    private readonly string _payloadField;
    private readonly string _consumerGroup;
    private readonly string _consumerName;
    private readonly ILogger<RedisChargerEventFeed> _logger;
    private bool _groupEnsured;

    public RedisChargerEventFeed(
        IServiceProvider serviceProvider,
        RedisTransportOptions options,
        ILogger<RedisChargerEventFeed> logger)
    {
        _database = serviceProvider
            .GetRequiredKeyedService<ConnectionMultiplexer>(RedisUtils.ConsumerConnectionMultiplexer)
            .GetDatabase();
        _stream = options.Events.Stream;
        _payloadField = options.Events.PayloadField;
        _consumerGroup = options.Events.ConsumerGroup;
        _consumerName = string.IsNullOrWhiteSpace(options.Events.ConsumerName)
            ? $"{Environment.MachineName}-{Environment.ProcessId}-{Guid.NewGuid():N}"
            : options.Events.ConsumerName;
        _logger = logger;
    }

    public async Task<IReadOnlyList<FeedEntry>> ReadAsync(int max, CancellationToken ct = default)
    {
        if (!_groupEnsured)
        {
            try
            {
                await _database
                    .StreamCreateConsumerGroupAsync(_stream, _consumerGroup, "0-0")
                    .ConfigureAwait(false);
                _groupEnsured = true;
            }
            catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
            {
                _groupEnsured = true;
            }
        }

        var entries = await _database
            .StreamReadGroupAsync(_stream, _consumerGroup, _consumerName, ">", max)
            .ConfigureAwait(false);

        return entries.Select(entry =>
        {
            var payload = entry[_payloadField];
            var bytes = payload.IsNull ? Array.Empty<byte>() : (byte[])payload!;
            return new FeedEntry(entry.Id.ToString(), bytes);
        }).ToArray();
    }

    public async Task AcknowledgeAsync(string id, CancellationToken ct = default)
    {
        var acknowledged = await _database
            .StreamAcknowledgeAsync(_stream, _consumerGroup, id)
            .ConfigureAwait(false);

        if (acknowledged == 0)
        {
            _logger.LogWarning(
                "Stream entry {EntryId} was not acknowledged (already claimed or trimmed?).",
                id);
        }
    }
}
