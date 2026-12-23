---
title: Instance Identity
description: Per-process identity and the delivery channel name derived from it.
sidebar_position: 6
---

# Instance Identity

Project: `Medinilla.Transport.Redis` (`Gateway/`)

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

Registered as a singleton by `GatewayRole.Register`, so the ID is generated once per host start.

```csharp
services.AddRedisTransport(o => ...).ForGateway();
```

## Consumers

| Consumer | Use |
| --- | --- |
| `RedisChargerIngress` | Written to `ChargerRoute.RoutingKey` for the charger route and to `QueuedMessageRequest.RoutingKey` on envelopes |
| `RedisDeliveryReader` | Channel passed to `IReceiver.ReceiveAsync` |
| `RedisDeliveryWorker` | Logs `instance.RoutingKey` at startup and on read errors |

## Properties

- Not configurable. Config would collide across replicas.
- Not persisted. A restarted process gets a new ID and a new delivery channel; charger route entries written by the old process expire after `OcppSequencing.RouteTtl` (90 seconds) because `GatewayRouteKeeper` no longer refreshes them.
- Never sent to the CSMS directly. The CSMS learns the channel from the charger route (`ChargerRoute.RoutingKey`) and from the `QueuedMessageRequest.RoutingKey` envelope field.
