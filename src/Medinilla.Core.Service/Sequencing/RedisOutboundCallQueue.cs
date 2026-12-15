using Google.Protobuf;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.SharedContracts.Comms;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using System.Runtime.CompilerServices;

namespace Medinilla.Core.Service.Sequencing;

internal sealed class RedisOutboundCallQueue : IOutboundCallQueue
{
    private readonly IDatabase _db;
    private readonly IServer _server;
    private readonly ILogger<RedisOutboundCallQueue> _logger;

    public RedisOutboundCallQueue(ConnectionMultiplexer producerMux, ILogger<RedisOutboundCallQueue> logger)
        : this(producerMux.GetDatabase(), producerMux.GetServer(producerMux.GetEndPoints()[0]), logger)
    {
    }

    internal RedisOutboundCallQueue(IDatabase db, IServer server, ILogger<RedisOutboundCallQueue> logger)
    {
        _db = db;
        _server = server;
        _logger = logger;
    }

    public async Task EnqueueAsync(string chargerId, OutboundCall call, CancellationToken ct = default)
    {
        var transaction = _db.CreateTransaction();
        _ = transaction.ListRightPushAsync(RedisOcppKeys.OutboundQueue(chargerId), Serialize(call));
        _ = transaction.ListRightPushAsync(RedisOcppKeys.ReadyQueue, chargerId);

        await transaction.ExecuteAsync().WaitAsync(ct);
    }

    public async Task<OutboundCall?> TryDequeueAsync(string chargerId, CancellationToken ct = default)
    {
        var raw = await _db.ListLeftPopAsync(RedisOcppKeys.OutboundQueue(chargerId)).WaitAsync(ct);

        if (raw.IsNull)
        {
            return null;
        }

        try
        {
            return Deserialize((byte[])raw!);
        }
        catch (InvalidProtocolBufferException ex)
        {
            _logger.LogError(ex, "Dropping corrupt outbound CALL for charger {ChargerId}.", chargerId);
            return null;
        }
    }

    public Task RequeueFrontAsync(string chargerId, OutboundCall call, CancellationToken ct = default)
        => _db.ListLeftPushAsync(RedisOcppKeys.OutboundQueue(chargerId), Serialize(call)).WaitAsync(ct);

    public async Task<bool> HasPendingAsync(string chargerId, CancellationToken ct = default)
    {
        var remaining = await _db.ListLengthAsync(RedisOcppKeys.OutboundQueue(chargerId)).WaitAsync(ct);
        return remaining > 0;
    }

    public Task SignalReadyAsync(string chargerId, CancellationToken ct = default)
        => _db.ListRightPushAsync(RedisOcppKeys.ReadyQueue, chargerId).WaitAsync(ct);

    public async IAsyncEnumerable<string> ListPendingChargersAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var prefix = RedisOcppKeys.OutboundQueue("");
        var pattern = $"{prefix}*";

        await foreach (var key in _server.KeysAsync(database: _db.Database, pattern: pattern).WithCancellation(ct))
        {
            var name = key.ToString();

            if (!name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (await _db.ListLengthAsync(key).WaitAsync(ct) == 0)
            {
                continue;
            }

            yield return name[prefix.Length..];
        }
    }

    private static byte[] Serialize(OutboundCall call)
        => new QueuedOutboundCall
        {
            MessageId = call.MessageId,
            Action = call.Action,
            Payload = ByteString.CopyFrom(call.Payload),
        }.ToByteArray();

    private static OutboundCall Deserialize(byte[] raw)
    {
        var call = QueuedOutboundCall.Parser.ParseFrom(raw);
        return new OutboundCall(call.MessageId, call.Action, call.Payload.ToByteArray());
    }
}
