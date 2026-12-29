using Medinilla.Core.Abstractions.Sequencing;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Core;

internal sealed class RedisChargerRouteTable : IChargerRouteTable
{
    private readonly IDatabase _db;

    public RedisChargerRouteTable(ConnectionMultiplexer producerMux)
        : this(producerMux.GetDatabase())
    {
    }

    internal RedisChargerRouteTable(IDatabase db)
    {
        _db = db;
    }

    public async Task<ChargerRoute?> GetAsync(string chargerId, CancellationToken ct = default)
    {
        var value = await _db.StringGetAsync(RedisOcppKeys.Route(chargerId)).WaitAsync(ct);
        return value.IsNull ? null : Parse(value.ToString());
    }

    public async Task<IReadOnlyDictionary<string, ChargerRoute>> GetManyAsync(
        IEnumerable<string> chargerIds,
        CancellationToken ct = default)
    {
        var ids = chargerIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<string, ChargerRoute>(StringComparer.Ordinal);
        }

        var keys = ids.Select(id => (RedisKey)RedisOcppKeys.Route(id)).ToArray();
        var values = await _db.StringGetAsync(keys).WaitAsync(ct);
        var routes = new Dictionary<string, ChargerRoute>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Length; i++)
        {
            if (!values[i].IsNull && Parse(values[i].ToString()) is { } route)
            {
                routes[ids[i]] = route;
            }
        }

        return routes;
    }

    public async Task RegisterAsync(string chargerId, ChargerRoute route, CancellationToken ct = default)
    {
        await _db.StringSetAsync(
            RedisOcppKeys.Route(chargerId),
            Format(route),
            OcppSequencing.RouteTtl).WaitAsync(ct);
    }

    public async Task RefreshAsync(string chargerId, ChargerRoute route, CancellationToken ct = default)
    {
        var key = RedisOcppKeys.Route(chargerId);
        var value = Format(route);

        var refresh = _db.CreateTransaction();
        refresh.AddCondition(Condition.StringEqual(key, value));
        _ = refresh.KeyExpireAsync(key, OcppSequencing.RouteTtl);
        if (await refresh.ExecuteAsync().WaitAsync(ct))
        {
            return;
        }

        var recreate = _db.CreateTransaction();
        recreate.AddCondition(Condition.KeyNotExists(key));
        _ = recreate.StringSetAsync(key, value, OcppSequencing.RouteTtl);
        await recreate.ExecuteAsync().WaitAsync(ct);
    }

    public async Task UnregisterAsync(string chargerId, ChargerRoute route, CancellationToken ct = default)
    {
        var key = RedisOcppKeys.Route(chargerId);
        var transaction = _db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(key, Format(route)));
        _ = transaction.KeyDeleteAsync(key);
        await transaction.ExecuteAsync().WaitAsync(ct);
    }

    private static string Format(ChargerRoute route)
        => $"{route.RoutingKey}|{route.ConnectionId}|{route.Protocol}";

    private static ChargerRoute? Parse(string value)
    {
        var protocolSeparator = value.LastIndexOf('|');
        if (protocolSeparator <= 0 || protocolSeparator == value.Length - 1)
        {
            return null;
        }

        var connectionSeparator = value.LastIndexOf('|', protocolSeparator - 1);
        if (connectionSeparator <= 0 || connectionSeparator == protocolSeparator - 1)
        {
            return null;
        }

        return new ChargerRoute(
            value[..connectionSeparator],
            value[(connectionSeparator + 1)..protocolSeparator],
            value[(protocolSeparator + 1)..]);
    }
}
