using Google.Protobuf;
using Medinilla.Core.Interfaces.Sequencing;
using Medinilla.Core.SharedContracts.Comms;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using System.Runtime.CompilerServices;

namespace Medinilla.Core.Service.Sequencing;

internal sealed class RedisOcppCallSequencer : IOcppCallSequencer
{
    private readonly IDatabase _db;
    private readonly IServer _server;
    private readonly ILogger<RedisOcppCallSequencer> _logger;

    public RedisOcppCallSequencer(ConnectionMultiplexer producerMux, ILogger<RedisOcppCallSequencer> logger)
        : this(producerMux.GetDatabase(), producerMux.GetServer(producerMux.GetEndPoints()[0]), logger)
    {
    }

    internal RedisOcppCallSequencer(IDatabase db, IServer server, ILogger<RedisOcppCallSequencer> logger)
    {
        _db = db;
        _server = server;
        _logger = logger;
    }

    public Task<bool> TryActivateInboundAsync(string chargerId, ActiveCall call, CancellationToken ct = default)
        => _db
            .StringSetAsync(
                OcppSequencing.ActiveKey(CallDirection.Inbound, chargerId),
                Format(call),
                OcppSequencing.ActiveKeyTtl,
                When.NotExists)
            .WaitAsync(ct);

    public async Task EnqueueOutboundAsync(string chargerId, OutboundCall call, CancellationToken ct = default)
    {
        var transaction = _db.CreateTransaction();
        _ = transaction.ListRightPushAsync(OcppSequencing.OutboundQueue(chargerId), Serialize(call));
        _ = transaction.ListRightPushAsync(OcppSequencing.ReadyQueue, chargerId);

        await transaction.ExecuteAsync().WaitAsync(ct);
    }

    public async Task<OutboundCall?> TryClaimNextOutboundAsync(string chargerId, string connectionId, CancellationToken ct = default)
    {
        var activeKey = OcppSequencing.ActiveKey(CallDirection.Outbound, chargerId);
        var placeholder = new ActiveCall($"claim:{Guid.NewGuid()}", connectionId);

        var claimed = await _db
            .StringSetAsync(activeKey, Format(placeholder), OcppSequencing.ActiveKeyTtl, When.NotExists)
            .WaitAsync(ct);

        if (!claimed)
        {
            return null;
        }

        var raw = await _db.ListLeftPopAsync(OcppSequencing.OutboundQueue(chargerId)).WaitAsync(ct);

        if (raw.IsNull)
        {
            await ReleaseAsync(CallDirection.Outbound, chargerId, placeholder, ct);
            return null;
        }

        OutboundCall call;
        try
        {
            call = Deserialize((byte[])raw!);
        }
        catch (InvalidProtocolBufferException ex)
        {
            _logger.LogError(ex, "Dropping corrupt outbound CALL for charger {ChargerId}.", chargerId);
            await ReleaseAsync(CallDirection.Outbound, chargerId, placeholder, ct);
            return null;
        }

        var final = new ActiveCall(call.MessageId, connectionId);

        var transaction = _db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(activeKey, Format(placeholder)));
        _ = transaction.StringSetAsync(activeKey, Format(final), OcppSequencing.ActiveKeyTtl);
        var swapped = await transaction.ExecuteAsync().WaitAsync(ct);

        if (!swapped)
        {
            // Lost the claim between the placeholder and the swap. Put the call back
            // so it is not silently dropped.
            await _db.ListLeftPushAsync(OcppSequencing.OutboundQueue(chargerId), raw).WaitAsync(ct);
            return null;
        }

        return call;
    }

    public async Task<ActiveCall?> GetActiveAsync(CallDirection direction, string chargerId, CancellationToken ct = default)
    {
        var value = await _db
            .StringGetAsync(OcppSequencing.ActiveKey(direction, chargerId))
            .WaitAsync(ct);

        return value.IsNull ? null : Parse(value.ToString());
    }

    public async Task<bool> ReleaseAsync(CallDirection direction, string chargerId, ActiveCall expected, CancellationToken ct = default)
    {
        var activeKey = OcppSequencing.ActiveKey(direction, chargerId);

        var transaction = _db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(activeKey, Format(expected)));
        _ = transaction.KeyDeleteAsync(activeKey);
        var cleared = await transaction.ExecuteAsync().WaitAsync(ct);

        if (!cleared || direction != CallDirection.Outbound)
        {
            return cleared;
        }

        var remaining = await _db.ListLengthAsync(OcppSequencing.OutboundQueue(chargerId)).WaitAsync(ct);
        if (remaining > 0)
        {
            await SignalReadyAsync(chargerId, ct);
        }

        return true;
    }

    public Task SignalReadyAsync(string chargerId, CancellationToken ct = default)
        => _db.ListRightPushAsync(OcppSequencing.ReadyQueue, chargerId).WaitAsync(ct);

    public async IAsyncEnumerable<(string ChargerId, ActiveCall Call, TimeSpan Age)> ScanActiveAsync(
        CallDirection direction,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var prefix = OcppSequencing.ActiveKey(direction, "");
        var pattern = $"{prefix}*";

        await foreach (var key in _server.KeysAsync(database: _db.Database, pattern: pattern).WithCancellation(ct))
        {
            var name = key.ToString();
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var value = await _db.StringGetAsync(key).WaitAsync(ct);
            var ttl = await _db.KeyTimeToLiveAsync(key).WaitAsync(ct);

            if (value.IsNull || ttl is null)
            {
                continue;
            }

            yield return (name[prefix.Length..], Parse(value.ToString()), OcppSequencing.ActiveKeyTtl - ttl.Value);
        }
    }

    public async IAsyncEnumerable<string> ScanStrandedOutboundAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var prefix = OcppSequencing.OutboundQueue("");
        var pattern = $"{prefix}*";

        await foreach (var key in _server.KeysAsync(database: _db.Database, pattern: pattern).WithCancellation(ct))
        {
            var name = key.ToString();

            if (!name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var chargerId = name[prefix.Length..];

            if (await _db.ListLengthAsync(key).WaitAsync(ct) == 0)
            {
                continue;
            }

            if (await _db.KeyExistsAsync(OcppSequencing.ActiveKey(CallDirection.Outbound, chargerId)).WaitAsync(ct))
            {
                continue;
            }

            yield return chargerId;
        }
    }

    private static string Format(ActiveCall call) => $"{call.MessageId}|{call.ConnectionId}";

    private static ActiveCall Parse(string value)
    {
        // The connection id is a Guid with no pipe, so split at the last one.
        var separator = value.LastIndexOf('|');
        return separator < 0
            ? new ActiveCall(value, string.Empty)
            : new ActiveCall(value[..separator], value[(separator + 1)..]);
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
