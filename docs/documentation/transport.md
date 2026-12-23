---
title: Transport
description: Queue primitives and the Redis connections behind them.
sidebar_position: 5
---

# Transport

Project: `Medinilla.Transport.Redis` (`src/Core/Medinilla.Transport.Redis`)

`Messaging/` holds the old RealTime primitives; their namespace is still `Medinilla.RealTime` (and `Medinilla.RealTime.Redis`).

## Interfaces

`Messaging/IMessagePublisher.cs`

```csharp
public interface IMessagePublisher : IDisposable
{
    Task PublishAsync(string channel, byte[] payload, CancellationToken ct = default);
}
```

`Messaging/Redis/RedisReceiverPrimitives.cs`

```csharp
public interface IReceiver : IDisposable
{
    Task<byte[]?> ReceiveAsync(string queue, CancellationToken ct = default);
}
```

## Redis implementations

`Messaging/Redis/RedisQueue.cs`

| Type | Command | Notes |
| --- | --- | --- |
| `RedisSender` | `RPUSH` | Implements `IMessagePublisher`; appends to the tail |
| `RedisReceiver` | `BLPOP` | 3-second block per call, retried until cancelled |

`ReceiveAsync` returns `null` only when the cancellation token fires. `RedisTimeoutException` is swallowed and the block is reissued. Other errors are logged and retried with exponential backoff from 100 ms up to 5 seconds.

## Connection multiplexers

Registered as keyed singletons by `AddRedisMessaging` in `Messaging/Redis/RedisServiceCollectionExtensions.cs`. Keys are exposed on `RedisUtils`.

| Key constant | Value | Used by |
| --- | --- | --- |
| `RedisUtils.ProducerConnectionMultiplexer` | `medinilla.producer` | `RedisSender`, `RedisRoutingTable`, `RedisChargerRouteTable`, `RedisChargerEventPublisher` |
| `RedisUtils.ConsumerConnectionMultiplexer` | `medinilla.consumer` | `RedisReceiver` (scoped `IReceiver`), `RedisChargerEventFeed` |
| `RedisUtils.SubscriptionConnectionMultiplexer` | `medinilla.subscription` | Registered lazily; no current consumer (the delivery reader uses `IReceiver`, which uses the consumer multiplexer) |

Each multiplexer gets its own `ClientName`. Registrations are lazy factories, so a process that never resolves a key never opens that connection.

## Service lifetimes

| Service | Lifetime |
| --- | --- |
| `IMessagePublisher` | Scoped |
| `IReceiver` | Scoped |
| `IInstanceIdentifier` | Singleton |
| `RedisDeliveryReader` | Scoped |
| `IChargerIngress` (`RedisChargerIngress`) | Scoped |
| `IChargerConnections` (`ConnectionRegistry`) | Singleton |
| `IChargerRouteTable` (`RedisChargerRouteTable`) | Singleton (Redis) or Singleton (InProcess) |
| `GatewayRouteKeeper` | Singleton, also registered as a hosted service in the gateway role |
| `IOcppMessageQueue` (`OcppJMessageQueue`) | Transient (one per `ChargerSocket`, registered by `AddOcppJSequencing()`) |
| `BaseOcppRoutingTable` | Scoped (Redis) or Singleton (InProcess) |
| `CoreMessageDispatcher` | Singleton |
| `IChargerEventFeed` | Singleton |
| `IChargerEventPublisher` | Scoped |
| `ConnectionMultiplexer` (all keys) | Singleton |

## Redis endpoint

`RedisTransportOptions.Uri`, default `localhost:6379`. There is no embedded Redis settings file; hosts pass the value through `AddRedisTransport(o => ...)` (`Redis:Uri` in the gateway and core hosts, `Webhooks:RedisUri` in the webhooks host). In `Medinilla.Core.Service`, the embedded `settings.json` is loaded as the lowest-priority configuration source, so `appsettings.json`, environment variables and the command line override it. See [Configuration](./configuration.md) and [docker/README.md](../../docker/README.md) for the container stacks.
