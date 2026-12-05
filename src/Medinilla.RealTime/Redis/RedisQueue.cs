using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.RealTime.Redis;

public sealed class RedisSender : ISender
{
    private readonly IDatabase _db;

    private const string RPUSH = "RPUSH";

    public RedisSender(ConnectionMultiplexer producerMux)
    {
        _db = producerMux.GetDatabase();
    }

    public async Task SendAsync(string queue, byte[] message, CancellationToken ct = default)
    {
        await _db.ExecuteAsync(RPUSH, queue, message).WaitAsync(ct);
    }

    public void Dispose() { }
}

public sealed class RedisReceiver : IReceiver
{
    private readonly IDatabase _db;
    private readonly ILogger<IReceiver> _log;

    private const string BLPOP = "BLPOP";
    private const int BlpopTimeoutSeconds = 3;

    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

    public RedisReceiver(ConnectionMultiplexer consumerMux, ILogger<IReceiver> log)
        : this(consumerMux.GetDatabase(), log)
    {
    }

    internal RedisReceiver(IDatabase db, ILogger<IReceiver> log)
    {
        _db = db;
        _log = log;
    }

    public Task<byte[]?> ReceiveAsync(string queue, CancellationToken ct = default) =>
        ReceiveWithRetryAsync(async () =>
        {
            var result = await _db.ExecuteAsync(BLPOP, queue, BlpopTimeoutSeconds.ToString())
                .WaitAsync(ct);

            return result is not null && !result.IsNull ? (byte[])result[1]! : null;
        }, queue, ct);

    public Task<ReceivedMessage?> ReceiveAnyAsync(IReadOnlyList<string> queues, CancellationToken ct = default) =>
        ReceiveWithRetryAsync(async () =>
        {
            var args = queues
                .Cast<object>()
                .Append(BlpopTimeoutSeconds.ToString())
                .ToArray();

            var result = await _db.ExecuteAsync(BLPOP, args).WaitAsync(ct);

            return result is not null && !result.IsNull
                ? new ReceivedMessage((string)result[0]!, (byte[])result[1]!)
                : null;
        }, string.Join(",", queues), ct);

    private async Task<T?> ReceiveWithRetryAsync<T>(
        Func<Task<T?>> receive,
        string queues,
        CancellationToken ct) where T : class
    {
        var retryDelay = InitialRetryDelay;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await receive();
                retryDelay = InitialRetryDelay;

                if (result is not null)
                {
                    return result;
                }
            }
            catch (RedisTimeoutException)
            {
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _log.LogError("RedisReceiver: {queues}: {error}", queues, ex.Message);

                try
                {
                    await Task.Delay(retryDelay, ct);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }

                retryDelay = TimeSpan.FromMilliseconds(Math.Min(
                    retryDelay.TotalMilliseconds * 2,
                    MaxRetryDelay.TotalMilliseconds));
            }
        }

        return null;
    }

    public void Dispose() { }
}