---
title: Transport
description: Queue primitives and the Redis connections behind them.
sidebar_position: 5
---

# Transport

Project: `Medinilla.Transport.Redis` (`src/Core/Medinilla.Transport.Redis`)

`Messaging/` holds the RealTime queue primitives; their namespaces are `Medinilla.RealTime` and `Medinilla.RealTime.Redis`.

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
| `RedisReceiver` | `BLPOP` | 3-second block per call; returns `null` when the block ends with no item |

`ReceiveAsync` returns `null` when the 3-second `BLPOP` block ends without an item or when `ct` is cancelled, including during a retry delay. `RedisTimeoutException` is swallowed and the block is reissued immediately. Other errors are logged and retried with exponential backoff from 100 ms up to 5 seconds.

## Connection multiplexers

Registered as keyed singletons by `AddRedisMessaging` in `Messaging/Redis/RedisServiceCollectionExtensions.cs`. Keys are exposed on `RedisUtils`. `AddRedisTransport` calls `AddRedisMessaging` only when no `IMessagePublisher` is already registered; a pre-registered `IMessagePublisher` suppresses the keyed multiplexers, `IMessagePublisher` and `IReceiver` registrations.

| Key property | Value | Used by |
| --- | --- | --- |
| `RedisUtils.ProducerConnectionMultiplexer` | `medinilla.producer` | `RedisSender`, `RedisRoutingTable`, `RedisChargerRouteTable`, `RedisChargerCredentialCache`, `RedisCredentialDisconnectBroadcaster`, `RedisChargerEventPublisher` |
| `RedisUtils.ConsumerConnectionMultiplexer` | `medinilla.consumer` | `RedisReceiver` (singleton `IReceiver`, used by `RedisWorkQueueWorker` and `RedisDeliveryReader`), `RedisChargerEventFeed` |
| `RedisUtils.SubscriptionConnectionMultiplexer` | `medinilla.subscription` | `RedisCredentialDisconnectSubscriber` (gateway role) |

Each multiplexer gets its own `ClientName`. Registrations are lazy factories, so a process that never resolves a key never opens that connection; only the gateway role resolves the subscription key.

## Service lifetimes

`AddRedisTransport` returns a builder; `.ForGateway()`, `.ForCore()`, `.ForEventPublisher()` and `.ForEventConsumer()` register the role-specific services. `AddInProcessTransport` registers the in-process variants. See [Configuration](./configuration.md#extension-methods).

| Service | Lifetime |
| --- | --- |
| `IMessagePublisher` | Singleton |
| `IReceiver` | Singleton |
| `IInstanceIdentifier` | Singleton |
| `RedisDeliveryReader` | Scoped |
| `IChargerIngress` (`RedisChargerIngress`) | Scoped (Redis) or Singleton (`InProcessChargerIngress`) |
| `IChargerTransport` (`ChargerTransport`) | Scoped (Redis) or Singleton (`InProcessChargerTransport`) |
| `IChargerConnections` (`ConnectionRegistry`) | Singleton (registered by `AddOcppWebSocketGateway()`) |
| `IChargerRouteTable` (`RedisChargerRouteTable`) | Singleton (Redis) or Singleton (`InMemoryChargerRouteTable`) |
| `GatewayRouteKeeper` | Singleton, also registered as a hosted service in the gateway role |
| `RedisCredentialDisconnectSubscriber` | Singleton, also registered as a hosted service in the gateway role |
| `IOcppMessageQueue` (`OcppJMessageQueue`) | Transient (one per `ChargerSocket`, registered by `AddOcppJSequencing()`) |
| `BaseOcppRoutingTable` | Scoped (Redis) or Singleton (InProcess) |
| `CoreMessageDispatcher` | Singleton |
| `RedisCredentialRequestHandler`, `KeyLoginReportHandler`, `OcppCommsHandler` | Scoped |
| `IChargerEventFeed` | Singleton (Redis or InProcess) |
| `IChargerEventPublisher` | Scoped (Redis) or Singleton (InProcess) |
| `ConnectionMultiplexer` (all keys) | Singleton |

`ConnectionRegistry.CloseAsync(chargerId, reason, keepCredentialKeyVersion, ct)` closes every socket of the charger whose stored credential key version is older than the threshold or absent; `keepCredentialKeyVersion: null` closes all sockets. The three-argument overload closes every socket. `IChargerConnections` declares the four-argument overload with a default implementation that calls the three-argument overload, so only `ConnectionRegistry` applies the threshold. See [Gateway](./gateway.md#connectionregistry).

## Protocols

The transport carries both OCPP 2.0.1 and OCPP 1.6J and does not parse frames. The gateway accepts `ocpp2.0.1` and `ocpp1.6` by default (`OcppProtocols`, `GatewayOptions.Protocols`; see [Gateway](./gateway.md#subprotocol-choice)). A session and its route store the negotiated subprotocol. `RedisChargerIngress` includes it in the work-queue `Comms` envelope. The work-queue dispatcher selects `OcppCommsHandler`, which resolves the keyed `IOcppCallRouter` for that protocol: `AddOcpp201()` registers `ocpp2.0.1` and `AddOcpp16()` registers `ocpp1.6`. It logs and drops an envelope whose protocol is empty or has no registered router. `InProcessChargerIngress` resolves the same keyed router directly.

## Redis endpoint

`RedisTransportOptions.Uri`, default `localhost:6379`. No embedded settings file defines a Redis URI; hosts pass the value through `AddRedisTransport(o => ...)` (`Redis:Uri` in the gateway and core hosts, `Webhooks:RedisUri` in the webhooks host). In `Medinilla.Core.Service`, the embedded `settings.json` is loaded as the lowest-priority configuration source, so `appsettings.json`, environment variables and the command line override it. See [Configuration](./configuration.md) and [docker/README.md](../../docker/README.md) for the container stacks.
