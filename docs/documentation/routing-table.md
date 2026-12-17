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
| TTL | 100 seconds |

## Redis commands

| Method | Command |
| --- | --- |
| `Add` | `SET routing:out:{messageId} action EX 100` |
| `Remove` | `DEL routing:out:{messageId}` |
| `TryGetValue` | `GET routing:out:{messageId}` |

## Behaviour

- `OcppCallRouter.DispatchReadyAsync` calls `Add(messageId, action)` before sending an outbound CALL.
- On a reply, `OcppCallRouter.HandleOutboundReplyAsync` first checks that the active outbound call matches the message id and connection id. `DispatchCommandReplyAsync` then looks up the action, removes the entry, runs the matching `IOcppChargerCommand.HandleResponse` for a CALLRESULT, and writes the audit row. A CALLERROR is audited without a command.
- A dispatch failure, outbound timeout (`OcppCallTimeoutSweeper.SweepAsync`), disconnect or replaced connection removes the entry.
- `TryGetValue` returns `null` when the key is absent or expired.
- This table is not used for socket addressing. Outbound addressing comes from `IChargerLocationStore`, and replies to inbound frames are sent using `IngressFrame.RoutingKey`.

`Medinilla.Transport.InProcess` provides `InMemoryRoutingTable`, which stores message-id-to-action entries in memory and expires them after `OcppSequencing.ActiveKeyTtl` (100 seconds, matching the Redis TTL).

## Registration

Registered by the core role:

```csharp
services.AddScoped<BaseOcppRoutingTable, RedisRoutingTable>();
```

inside `AddRedisTransport(o => ...).ForCore()`. The in-process transport registers its in-memory implementation as a singleton.
