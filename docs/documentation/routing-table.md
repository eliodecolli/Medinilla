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

## Implementation

`Core/RedisRoutingTable.cs` — `internal class RedisRoutingTable(IServiceProvider sp) : BaseOcppRoutingTable`

```csharp
internal class RedisRoutingTable(IServiceProvider sp) : BaseOcppRoutingTable
```

Uses the producer connection multiplexer.

| Constant | Value |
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

- `OcppCallRouter.SubmitCallAsync` calls `Add(messageId, action)` before sending an outbound CALL through `IChargerTransport`.
- On a reply, `OcppCallRouter.HandleOutboundReplyAsync` looks up the action, removes the entry, runs the matching `IOcppChargerCommand.HandleResponse` for a CALLRESULT, and writes the audit row. A CALLERROR is audited without a command. An unknown message id is logged and dropped. Replies do not read or write the charger route table.
- The per-socket `OcppJMessageQueue` drops replies on the wire that do not match the connection's in-flight id before they reach Core.
- A routing-table add or send failure in `SubmitCallAsync` removes the entry. Synthetic CALLERRORs produced by the socket's queue for timeouts (`"Timed out"`) and disconnects (`"Error contacting charging station"`) carry the original message id, so they arrive as normal replies, close the audit row and remove the entry.
- `TryGetValue` returns `null` when the key is absent or expired.
- This table is not used for socket addressing. Outbound addressing and reply routing both come from `IChargerRouteTable`; only when the route table has no entry do replies to inbound CALLs fall back to the frame's routing key and connection id.

`Medinilla.Transport.InProcess` provides `InMemoryRoutingTable`, which stores message-id-to-action entries in memory and expires them after `OcppSequencing.RoutingEntryTtl` (1 hour, matching the Redis TTL).

## Registration

Registered by the core role:

```csharp
services.AddScoped<BaseOcppRoutingTable, RedisRoutingTable>();
```

inside `AddRedisTransport(o => ...).ForCore()`. The in-process transport registers its in-memory implementation as a singleton.
