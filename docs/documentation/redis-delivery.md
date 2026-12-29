---
title: Redis Delivery
description: Per-instance delivery reader and worker for the gateway host.
sidebar_position: 7
---

# Redis Delivery

Project: `Medinilla.Transport.Redis` (`Gateway/`)

One delivery worker per gateway host instance. Each instance consumes only its own delivery channel (`IInstanceIdentifier.RoutingKey`, `medinilla.ws.{instanceId}.response`; see [Instance Identity](./instance-identity.md)). The same channel and reader serve OCPP 2.0.1 and OCPP 1.6J connections; the negotiated subprotocol is stored on the `ChargerSession`, and delivery does not branch on it.

For each parsed `QueuedMessageResponse`, `RedisDeliveryReader` completes a pending credential lookup, drops an entry without a payload, or forwards the frame to `IChargerConnections` (the gateway's `ConnectionRegistry`). `ConnectionRegistry.SendAsync` matches the charger and latest connection id and calls `ChargerSocket.WriteAsync`. `WriteAsync` returns `false` without calling `FromCore` when there is no session or the socket is not open. Otherwise it runs the socket's `IOcppMessageQueue.FromCore`, forwards any `ToCore` frames through `IChargerIngress`, then writes the returned `ToCharger` frames and returns whether every write succeeded. See [Gateway](./gateway.md) and [Sequencing](./sequencing.md).

## `RedisDeliveryReader`

`Gateway/RedisDeliveryReader.cs`

```csharp
public sealed class RedisDeliveryReader(
    IReceiver receiver,
    IInstanceIdentifier instance,
    IChargerConnections connections,
    CredentialRequestTracker credentialRequests,
    ILogger<RedisDeliveryReader> logger)
{
    public Task<bool> ReadOnceAsync(CancellationToken ct);
}
```

Each call:

1. `receiver.ReceiveAsync(instance.RoutingKey, ct)` — one `BLPOP` at a time. Returns `false` when the call returns no payload (the BLPOP block ends or the token is cancelled; see [Transport](./transport.md#redis-implementations)).
2. Parses `QueuedMessageResponse`. On `InvalidProtocolBufferException`, logs a warning, drops the entry and returns `true`.
3. If `CredentialReply` is set, calls `credentialRequests.Complete(response.CredentialReply)` and returns `true`. Nothing is sent to a connection. A reply whose `RequestId` is unknown is ignored (the tracker's `false` result is not logged). See [Charger Authentication](./charger-authentication.md#requestreply-on-the-existing-queues).
4. If `Payload` is null, logs a warning, drops the entry and returns `true`.
5. Calls `connections.SendAsync(response.ClientIdentifier, response.Payload.ConnectionIdentifier, response.Payload.Payload.ToByteArray(), ct)` without awaiting it.
   - A synchronous throw is caught and logged.
   - A faulted returned task is logged by a fault-only continuation.
6. Returns `true`.

Delivery of frames is **at-most-once**: the list item is already popped, sends are fire-and-forget, and there is no acknowledgement or retry. Per-charger ordering is not enforced here; `ConnectionRegistry` drops deliveries whose connection id is not the latest registered connection for the charger.

| Condition | Result |
| --- | --- |
| Receiver returns `null` (BLPOP block ends with no item, or token cancelled) | `ReadOnceAsync` returns `false`; the worker loops, or exits when cancelled |
| Malformed payload | Warning logged, dropped; loop continues |
| `CredentialReply` present | Completed on `CredentialRequestTracker`; no connection send; loop continues |
| `Payload` null | Warning logged, dropped; loop continues |
| No connection or connection id mismatch | `ConnectionRegistry.SendAsync` logs a warning and returns `false`; the result is ignored and the entry is dropped |
| Matched connection, but socket has no session or is not open | `ChargerSocket.WriteAsync` returns `false` without logging; the result is ignored and the entry is dropped |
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

The public constructor uses a one-second backoff; an internal overload takes a custom `TimeSpan` backoff. The worker logs its `instance.RoutingKey`, creates one scope, resolves `RedisDeliveryReader`, and loops on `ReadOnceAsync(stoppingToken)`. A read error is logged and the worker delays for the backoff (cancellation during the delay returns) before reading again. Cancellation ends the worker cleanly. Each process has its own routing key, so replicas do not consume each other's delivery channels.

## Lifecycle and registration

`ForGateway()` registers the gateway Redis services: `IInstanceIdentifier` (`InstanceIdentifier`), `IChargerRouteTable` (`RedisChargerRouteTable`, `TryAdd`), scoped `IChargerIngress` (`RedisChargerIngress`), scoped `RedisDeliveryReader`, singleton `GatewayRouteKeeper` (also hosted), `IChargerCredentialCacheReader` (`RedisChargerCredentialCache`, `TryAdd`), singleton `CredentialRequestTracker` (`TryAdd`), scoped `RedisChargerCredentialSource` replacing `IChargerCredentialSource`, scoped `RedisChargerCredentialLoginReporter` replacing `IChargerCredentialLoginReporter`, and singleton hosted `RedisCredentialDisconnectSubscriber`. Credential wiring is described in [Charger Authentication](./charger-authentication.md).

The delivery worker is opt-in: `AddRedisDeliveryWorker()` only registers hosted `RedisDeliveryWorker`; the reader is registered by `ForGateway()`. Gateway host composition:

```csharp
services.AddOcppWebSocketGateway(configuration, environment); // or the configure overload
services.AddRedisTransport(o =>
{
    o.Uri = configuration["Redis:Uri"] ?? o.Uri;
    o.WorkQueue = configuration["Comms:RequestQueue"] ?? o.WorkQueue;
}).ForGateway();
services.AddRedisDeliveryWorker();
services.AddOcppJSequencing();
```

Requires an `IChargerConnections` implementation, provided by `AddOcppWebSocketGateway()` as `ConnectionRegistry`. `AddOcppJSequencing()` registers the transient `IOcppMessageQueue` each `ChargerSocket` resolves; without it the socket cannot be resolved. See [Gateway](./gateway.md) and [Sequencing](./sequencing.md).

## Not used by the CSMS

The core host (`ForCore()` and `AddRedisWorkQueueWorker()`) consumes the shared work queue (default `medinilla.core.request`) through `RedisWorkQueueWorker` and `RedisCoreMessageSource`. Core handles credential requests from that queue with `RedisCredentialRequestHandler` and publishes `CredentialReply` responses onto the requesting gateway's delivery channel. The delivery reader is a gateway-role component only; the core host never registers `AddRedisDeliveryWorker()`. See [CSMS Service](./csms-service.md) and [Charger Authentication](./charger-authentication.md#requestreply-on-the-existing-queues).
