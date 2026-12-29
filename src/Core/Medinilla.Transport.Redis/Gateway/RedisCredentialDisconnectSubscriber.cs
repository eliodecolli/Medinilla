using Google.Protobuf;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Credentials;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Medinilla.Transport.Redis.Gateway;

internal sealed class RedisCredentialDisconnectSubscriber(
    ISubscriber subscriber,
    IChargerConnections connections,
    ILogger<RedisCredentialDisconnectSubscriber> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private static readonly RedisChannel Channel = RedisChannel.Literal(RedisCredentialKeys.DisconnectChannel);

    internal int Subscribed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await subscriber.SubscribeAsync(Channel, OnMessage);
                Volatile.Write(ref Subscribed, 1);
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Volatile.Write(ref Subscribed, 0);
                logger.LogError(ex, "Credential disconnect subscription failed.");
                try
                {
                    await Task.Delay(RetryDelay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        try
        {
            await subscriber.UnsubscribeAsync(Channel, OnMessage);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not unsubscribe from credential disconnects.");
        }
    }

    private void OnMessage(RedisChannel channel, RedisValue value)
    {
        _ = HandleAsync(value);
    }

    private async Task HandleAsync(RedisValue value)
    {
        try
        {
            if (!value.HasValue)
            {
                return;
            }

            var message = ChargerCredentialDisconnect.Parser.ParseFrom((byte[])value!);
            if (string.IsNullOrEmpty(message.ClientIdentifier))
            {
                return;
            }

            if (message.Revoked)
            {
                await connections.CloseAsync(
                    message.ClientIdentifier,
                    "Credential revoked",
                    CancellationToken.None);
                return;
            }

            await connections.CloseAsync(
                message.ClientIdentifier,
                "Credential changed",
                message.KeyVersion > 0 ? message.KeyVersion : null,
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not apply a credential disconnect broadcast.");
        }
    }
}
