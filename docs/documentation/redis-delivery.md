---
title: Redis Delivery
description: Per-instance delivery reader and worker for the gateway host.
sidebar_position: 7
---

# Redis Delivery

Project: `Medinilla.Transport.Redis` (`Gateway/`)

One worker per gateway host instance. Each instance consumes only its own delivery channel (`IInstanceIdentifier.RoutingKey`, `medinilla.ws.{instanceId}.response`) and forwards each parsed frame to `IChargerConnections` (the gateway's `ConnectionRegistry`), which matches the charger and connection id and calls `ChargerSocket.WriteAsync`. The socket's per-socket `IOcppMessageQueue.FromCore` applies the outbound sequencing rules and returns the frames the socket writes.

## `RedisDeliveryReader`

`Gateway/RedisDeliveryReader.cs`

```csharp
public sealed class RedisDeliveryReader(
    IReceiver receiver,
    IInstanceIdentifier instance,
    IChargerConnections connections,
    ILogger<RedisDeliveryReader> logger)
{
    public Task<bool> ReadOnceAsync(CancellationToken ct);
}
```

Each call:

1. `receiver.ReceiveAsync(instance.RoutingKey, ct)` — one `BLPOP` at a time. Returns `false` when nothing arrives.
2. Parses `QueuedMessageResponse`. On `InvalidProtocolBufferException`, logs a warning, drops the entry and returns `true`.
3. Calls `connections.SendAsync(response.ClientIdentifier, response.Payload.ConnectionIdentifier, response.Payload.Payload.ToByteArray(), ct)` without awaiting it.
   - A synchronous throw is caught and logged.
   - A faulted returned task is logged by a fault-only continuation.
4. Returns `true`.

Delivery is **at-most-once**: the list item is already popped, sends are fire-and-forget, and there is no acknowledgement or retry. Per-charger ordering is not enforced here; `ConnectionRegistry` drops deliveries whose connection id does not match the live socket.

| Condition | Result |
| --- | --- |
| Nothing arrives before timeout | `ReadOnceAsync` returns `false`, loop continues |
| Malformed payload | Dropped and logged, loop continues |
| No connection or connection id mismatch | `IChargerConnections.SendAsync` logs and returns `false`; entry is dropped |
| Send throws synchronously | Logged, loop continues |
| Send returns a faulted task | Logged by fault-only continuation, loop continues |
| Token cancelled | Loop returns |

## `RedisDeliveryWorker`

`Gateway/RedisDeliveryWorker.cs` — `internal sealed class RedisDeliveryWorker : BackgroundService`

```csharp
RedisDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IInstanceIdentifier instance,
    ILogger<RedisDeliveryWorker> logger)
```

The worker logs its `instance.RoutingKey`, creates one scope, resolves `RedisDeliveryReader`, and loops on `ReadOnceAsync(stoppingToken)`. A read error is logged and the worker backs off for one second (an internal constructor takes a custom backoff for tests) before reading again. Cancellation ends the worker cleanly. It never competes with other replicas because each instance has a unique routing key.

## Lifecycle and registration

`ForGateway()` registers `IInstanceIdentifier`, `RedisChargerIngress`, `RedisDeliveryReader`, the Redis `IChargerRouteTable` (`RedisChargerRouteTable`), and the hosted `GatewayRouteKeeper` route refresher. The delivery worker is opt-in:

```csharp
services.AddRedisTransport(o =>
{
    o.Uri = configuration["Redis:Uri"] ?? o.Uri;
    o.WorkQueue = configuration["Comms:RequestQueue"] ?? o.WorkQueue;
}).ForGateway();
services.AddRedisDeliveryWorker();
services.AddOcppJSequencing();
```

Requires an `IChargerConnections` implementation, provided by `AddOcppWebSocketGateway()`. `AddOcppJSequencing()` registers the transient `IOcppMessageQueue` each `ChargerSocket` resolves; without it the socket cannot be resolved.

## Not used by the CSMS

The core host consumes the shared work queue (`medinilla.core.request`) through `RedisWorkQueueWorker` and `RedisCoreMessageSource`. The delivery reader is a gateway-role component only; the core host never registers `AddRedisDeliveryWorker()`.
