---
title: Instance Identity
description: Per-process identity and the delivery channel name derived from it.
sidebar_position: 6
---

# Instance Identity

Project: `Medinilla.Transport.Redis` (`Gateway/`)

One identity per gateway host process. Every WebSocket connection hosted by that process, for OCPP 2.0.1 and OCPP 1.6J, shares the same delivery channel. Delivery is described in [Redis Delivery](./redis-delivery.md).

## Interface

`Gateway/IInstanceIdentifier.cs`

```csharp
public interface IInstanceIdentifier
{
    string InstanceId { get; }
    string RoutingKey { get; }
}
```

## Implementation

`Gateway/InstanceIdentifier.cs` — `internal sealed class InstanceIdentifier`

| Member | Value |
| --- | --- |
| `InstanceId` | First 8 chars of `Guid.NewGuid().ToString("N")` |
| `RoutingKey` | `medinilla.ws.{InstanceId}.response` |

Registered as a singleton by `GatewayRole.Register` through `ForGateway()`, so the ID is generated once per host. The delivery worker is registered separately by `AddRedisDeliveryWorker()`.

```csharp
services.AddRedisTransport(o => ...).ForGateway();
services.AddRedisDeliveryWorker();
```

## Consumers

| Consumer | Use |
| --- | --- |
| `RedisChargerIngress` | `RoutingKey` in the `ChargerRoute` written to the route table, and `QueuedMessageRequest.RoutingKey` on `OcppFrame` and `ClientDisconnect` envelopes |
| `RedisChargerCredentialSource` | `QueuedMessageRequest.RoutingKey` on credential request envelopes; see [Charger Authentication](./charger-authentication.md) |
| `RedisChargerCredentialLoginReporter` | `QueuedMessageRequest.RoutingKey` on key login report envelopes; see [Charger Authentication](./charger-authentication.md) |
| `RedisDeliveryReader` | Channel passed to `IReceiver.ReceiveAsync`; reads frame deliveries and credential replies |
| `RedisDeliveryWorker` | Logs `instance.RoutingKey` at startup and on read errors |

## Properties

- Not configurable. Config would collide across replicas.
- Not persisted. A restarted process gets a new ID and a new delivery channel. `GatewayRouteKeeper` refreshes tracked routes every `OcppSequencing.RouteRefreshInterval` (30 seconds); after the process stops, charger route entries written by it expire within `OcppSequencing.RouteTtl` (90 seconds) of their last refresh.
- Not sent to chargers; it appears only in Redis transport metadata and logs. The CSMS receives it in the `QueuedMessageRequest.RoutingKey` envelope field on inbound frames, credential requests and key login reports. Outbound messages and replies to inbound CALLs use `ChargerRoute.RoutingKey` from the route table; a reply to an inbound CALL falls back to the envelope's `RoutingKey` only when the route table has no entry. Credential replies are published to the request's `RoutingKey`.
