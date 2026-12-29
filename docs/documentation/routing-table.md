---
title: Routing Table
description: Maps an outbound OCPP message id to the command action awaiting its reply.
sidebar_position: 6
---

# Routing Table

Project: `Medinilla.Transport.Redis` (`Core/`)

## Interface

`Medinilla.Core.Abstractions/Sequencing/OcppRoutingTable.cs`

```csharp
public abstract class BaseOcppRoutingTable : IRoutingTable<string>
{
    public abstract Task Add(string messageId, string value);
    public abstract Task Remove(string messageId);
    public abstract Task<string?> TryGetValue(string messageId);
}
```

`IRoutingTable<T>` (`Medinilla.Core.Abstractions/Sequencing/IRoutingTable.cs`) is an internal interface declaring `TryGetValue`, `Remove` and `Add`. Both the OCPP 1.6J and OCPP 2.0.1 routers use `BaseOcppRoutingTable`; entries are message id to action and carry no protocol.

## Implementation

`Core/RedisRoutingTable.cs` — `internal class RedisRoutingTable(IServiceProvider sp) : BaseOcppRoutingTable`

```csharp
internal class RedisRoutingTable(IServiceProvider sp) : BaseOcppRoutingTable
```

Uses the producer connection multiplexer (`RedisUtils.ProducerConnectionMultiplexer`; see [Transport](./transport.md#connection-multiplexers)). `Add`, `Remove` and `TryGetValue` throw `InvalidOperationException` when that keyed multiplexer is not registered.

| Setting | Value |
| --- | --- |
| Key format | `routing:out:{messageId}` |
| TTL | 1 hour (`OcppSequencing.RoutingEntryTtl`) |

## Redis commands

| Method | Command |
| --- | --- |
| `Add` | `SET routing:out:{messageId} action` with a 1-hour expiry (`OcppSequencing.RoutingEntryTtl`) |
| `Remove` | `DEL routing:out:{messageId}` |
| `TryGetValue` | `GET routing:out:{messageId}` |

## Behaviour

- `OcppCallRouter.SubmitCallAsync` resolves the charger route and requires its protocol to match the router profile, then registers the command audit row, calls `Add(messageId, action)`, and sends the outbound CALL through `IChargerTransport`. A missing route throws `ChargerNotConnectedException` without adding an entry; a protocol mismatch records a failed audit row and throws `OcppProtocolNotSupportedException` without adding an entry or sending. See [Message Flows](./message-flows.md#csms-initiated-call).
- On a reply, `OcppCallRouter.HandleOutboundReplyAsync` looks up the action and removes the entry. For a CALLRESULT it runs the matching command's `HandleResponse`; a missing command writes a failed audit row. For a CALLERROR it runs the matching command's `HandleError` when one is registered. Both reply types write the audit result through `ICommandExecutionService.SetExecutionResult`. An unknown message id is logged and dropped without an audit update. Handling a reply to an outbound CALL neither reads nor writes the charger route table. See [Message Flows](./message-flows.md#command-audit).
- The per-socket `OcppJMessageQueue` drops a CALLRESULT or CALLERROR from the charger that does not match the connection's in-flight outbound id before it reaches Core (see [Sequencing](./sequencing.md#flows)).
- A routing-table `Add` failure or transport send failure in `SubmitCallAsync` records `"Error contacting charging station"` as the audit result and removes the entry. Synthetic CALLERRORs produced by the socket's queue for timeouts (`"Timed out"`) and disconnects (`"Error contacting charging station"`) carry the original message id, so they take the normal reply path, close the audit row and remove the entry. See [Sequencing](./sequencing.md#timeouts) and [Disconnect](./sequencing.md#disconnect).
- `TryGetValue` returns `null` when the key is absent or expired.
- This table is not used for socket addressing. Outbound addressing and replies to inbound CALLs read `IChargerRouteTable`; only when the route table has no entry does a reply to an inbound CALL fall back to the frame's routing key and connection id, with the router's own protocol.

`Medinilla.Transport.InProcess` provides `InMemoryRoutingTable` (`Sequencing/InMemoryRoutingTable.cs`), which stores message-id-to-action entries in memory. Expired entries (after `OcppSequencing.RoutingEntryTtl`, 1 hour, matching the Redis TTL) are removed lazily when `TryGetValue` reads them; there is no background sweep. `Add` overwrites an existing entry and resets its TTL. `InMemoryRoutingTable` and its `InMemoryRoutingTableStore` are registered as singletons.

## Registration

Registered by the core role:

```csharp
services.AddScoped<BaseOcppRoutingTable, RedisRoutingTable>();
```

inside `AddRedisTransport(o => ...).ForCore()`. The table is scoped; the keyed OCPP 1.6J and 2.0.1 routers in a scope share the same instance. The in-process transport registers `InMemoryRoutingTable` and its store as singletons via `AddInProcessTransport()`, and registers `BaseOcppRoutingTable` as a singleton resolving to that same `InMemoryRoutingTable` instance.
