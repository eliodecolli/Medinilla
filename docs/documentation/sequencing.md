---
title: Sequencing
description: Per-connection OCPP-J call sequencing at the gateway.
sidebar_position: 8
---

# Sequencing

Project: `Medinilla.Sequencing` (`src/Core/Medinilla.Sequencing`)

Sequencing is a per-connection rule: one CALL in flight per direction on each socket. Its state lives in the gateway process with the socket owner, in memory. Core is stateless about sequencing.

OCPP-J framing (`[2,id,action,payload]`, `[3,id,payload]`, `[4,id,code,desc,details]`) and the one-in-flight rule are the same in OCPP 1.6J and 2.0.1. The library only reads the message type and message id, so it is protocol-version agnostic.

## Entry point

`ServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddOcppJSequencing(
    this IServiceCollection services,
    Action<OcppJSequencingOptions>? configure = null)
```

`AddOcppJSequencing()` decorates the two gateway seams:

- `IChargerIngress` (socket -> Core), wrapped by `SequencingChargerIngress`.
- `IChargerConnections` (Core -> socket), wrapped by `SequencingChargerConnections`.

Both decorators share one singleton `ConnectionSequencer` that holds the per-connection state. Call `AddOcppJSequencing()` after both seams are registered, after `AddOcppWebSocketGateway()` and the transport. It replaces each existing registration with a decorator that wraps the original and preserves the original lifetime. If either seam is missing it throws an `InvalidOperationException`.

A scoped or transient original ingress or connections is resolved from a fresh DI scope for each call through `IServiceScopeFactory`, so the singleton sequencer never captures a scoped dependency. A singleton original is created once from the root provider and reused, so it keeps its own state.

The method also registers the hosted `SequencingTimeoutSweeper`.

## Options

`OcppJSequencingOptions` is bound from `Ocpp:Sequencing` when an `IConfiguration` is available. An optional `configure` delegate is applied after configuration binding.

```json
{
  "Ocpp": {
    "Sequencing": {
      "InboundQueueLimit": 3,
      "CallTimeout": "00:01:30",
      "SweepInterval": "00:00:05"
    }
  }
}
```

| Setting | Default | Meaning |
| --- | --- | --- |
| `InboundQueueLimit` | 3 | Max queued inbound CALLs per connection, not counting the one in flight. |
| `CallTimeout` | 90 seconds (`00:01:30`) | How long an inbound or outbound lane may stay busy before the sweeper clears it. |
| `SweepInterval` | 5 seconds (`00:00:05`) | How often the sweeper checks for timed-out lanes. |

## Per-connection state

State is keyed by `(ChargerId, ConnectionId)`. It is created on `ConnectAsync` and removed on `DisconnectAsync`. Under one lock it holds:

- inbound id and when it was set; inbound FIFO of raw frames
- outbound id and when it was set; outbound FIFO of raw frames

Decisions are made under the lock; I/O runs outside it. When a lane frees and its queue is not empty, the head is popped and the lane's id is set to it in the same locked step (hand-over). The frame is then forwarded outside the lock. A lane is never free while its queue has items, so nothing can overtake a queued call.

## Flows

### Frames from the charger (`SequencingChargerIngress.FrameAsync`)

| Frame | Behaviour |
| --- | --- |
| CALL | Inbound lane free: take it and forward to the inner ingress. Busy: queue it. If the queue is already at `InboundQueueLimit`, write `[4,id,"GenericError","Inbound queue full.",{}]` straight back to the socket through the inner `IChargerConnections` and drop it. |
| CALLRESULT / CALLERROR | Matches the outbound id: clear the lane, forward the reply to the inner ingress, then hand the outbound lane to the next queued CALL and send it to the socket through the inner connections. No match: log and drop. |
| Unparseable or unknown type | Forward unchanged to the inner ingress. |

Queue-full errors bypass the inner ingress and never reach Core.

### Frames to the charger (`SequencingChargerConnections.SendAsync`)

| Frame | Behaviour |
| --- | --- |
| CALL (from Core) | Outbound lane free: take it and send through the inner connections. Busy: queue it and return `true` (accepted). There is no outbound queue limit. |
| CALLRESULT / CALLERROR (Core reply to an inbound CALL) | Matches the inbound id: clear the lane, send the reply through the inner connections, then hand the inbound lane to the next queued CALL and forward it to the inner ingress. No match: log and drop (for example a late reply after a timeout). |
| Unknown connection (no state) | Pass through to the inner connections unchanged. |

A frame with an unknown layout is also passed through unchanged.

## Timeouts

`SequencingTimeoutSweeper` is a hosted `BackgroundService` ticking every `SweepInterval`. `ConnectionSequencer.SweepAsync` checks each connection:

- Inbound lane busy longer than `CallTimeout` (Core never answered): clear it and hand the lane to the next queued inbound CALL through the inner ingress.
- Outbound lane busy longer than `CallTimeout` (charger never answered): clear it, forward a synthetic `[4,id,"GenericError","Timed out",{}]` to the inner ingress so Core records the failure through its normal CALLERROR path, then hand the lane to the next queued outbound CALL through the inner connections.

A late reply for a timed-out call no longer matches the lane id and is logged and dropped.

## Disconnect

`DisconnectAsync` marks and removes the connection state, then:

1. For the in-flight outbound CALL and every queued outbound CALL, forward a synthetic `[4,id,"GenericError","Error contacting charging station",{}]` to the inner ingress.
2. Forward the disconnect itself to the inner ingress.

Queued inbound CALLs are dropped; the charger will retry them. The synthetic errors are how Core closes command audit rows. Core keeps no lane state of its own.

## Wiring

`Medinilla.Core.WebApi` and `Medinilla.Monolith` call `AddOcppJSequencing()` after the gateway and transport registrations. `Medinilla.Core.Service` has no sockets and does not call it.

The `Ocpp:Sequencing` section lives in the WebApi and Monolith `appsettings.json`; `Medinilla.Core.Service` has no sequencing settings. See [Components](./components.md), [Configuration](./configuration.md) and [Message Flows](./message-flows.md).
