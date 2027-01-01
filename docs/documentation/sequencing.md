---
title: Sequencing
description: Per-socket OCPP-J call sequencing at the gateway.
sidebar_position: 8
---

# Sequencing

Project: `Medinilla.Sequencing` (`src/Core/Medinilla.Sequencing`)

Sequencing is a per-socket rule: one CALL in flight per direction on each socket. Each gateway `ChargerSocket` owns one `IOcppMessageQueue` instance (`OcppJMessageQueue`) and its state lives in memory with the socket. The queue only returns what to send to Core and what to write to the charger (`OcppQueueActions`); the socket performs all I/O. Core is stateless about sequencing.

OCPP-J framing (`[2,id,action,payload]`, `[3,id,payload]`, `[4,id,code,desc,details]`) and the one-in-flight rule are the same in OCPP 1.6J and 2.0.1. The gateway accepts both `ocpp2.0.1` and `ocpp1.6` connections and runs each through the same `ChargerSocket` and queue; the negotiated subprotocol is stored on the session for Core's router and does not change sequencing. The library only reads the message type and message id, so it is protocol-version agnostic.

## Entry point

`ServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddOcppJSequencing(
    this IServiceCollection services,
    Action<OcppJSequencingOptions>? configure = null)
```

`AddOcppJSequencing()` registers a transient `IOcppMessageQueue` mapped to `OcppJMessageQueue`, so each gateway `ChargerSocket` gets its own queue. It registers `TimeProvider.System` only when no `TimeProvider` is registered, binds `Ocpp:Sequencing` to `OcppJSequencingOptions` when an `IConfiguration` is already registered, and applies the optional `configure` delegate after configuration binding. It adds `IOcppMessageQueue` unconditionally, without checking for an existing registration, and registers no hosted service.

A gateway host without `AddOcppJSequencing()` cannot resolve `ChargerSocket`, because it depends on `IOcppMessageQueue`. A host that validates the container on build fails at startup; otherwise the first connection that resolves the socket fails.

## Options

`OcppJSequencingOptions` is bound from `Ocpp:Sequencing` when an `IConfiguration` is already registered. An optional `configure` delegate is applied after configuration binding.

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
| `InboundQueueLimit` | 3 | Max queued inbound CALLs per socket, not counting the one in flight. A value of 0 or less rejects every additional inbound CALL while one is in flight. |
| `CallTimeout` | 90 seconds (`00:01:30`) | How long a lane may stay busy before `Sweep` clears it. The clock starts when a CALL takes the lane (including after hand-over), not when it is queued. |
| `SweepInterval` | 5 seconds (`00:00:05`) | How often the socket's sweep timer calls `Sweep` (`IOcppMessageQueue.SweepInterval`). A non-positive value disables the timer. |

## Per-socket state

State lives inside each socket's `OcppJMessageQueue` instance. Under one lock it holds:

- inbound id and when it was set; inbound FIFO of raw frames
- outbound id and when it was set; outbound FIFO of raw frames
- a closed flag

Decisions are made under the lock; I/O is performed by the socket outside the queue. When a lane frees and its queue is not empty, the head is popped and the lane's id is set to it in the same locked step (hand-over). The frame is returned in `OcppQueueActions` for the socket to forward to Core (inbound) or write to the charger (outbound). A lane is never free while its queue has items, so nothing can overtake a queued call.

## Flows

`OcppQueueActions` carries two lists: `ToCore` frames the socket forwards through `IChargerIngress.FrameAsync`, and `ToCharger` frames the socket writes to the WebSocket. `OcppQueueActions.None` is the empty result.

### Frames from the charger (`IOcppMessageQueue.FromCharger`)

| Frame | Behaviour |
| --- | --- |
| CALL | Inbound lane free: take it and return it in `ToCore`. Busy: queue it. If the queue is already at `InboundQueueLimit`, return `[4,id,"GenericError","Inbound queue full.",{}]` in `ToCharger` and drop it. |
| CALLRESULT / CALLERROR | Matches the outbound id: clear the lane, return the reply in `ToCore`, then hand the outbound lane to the next queued CALL and return that CALL in `ToCharger`. No match: log a warning and drop. |
| Unparseable or unknown type | Return unchanged in `ToCore`. |

Queue-full errors are returned in `ToCharger` and never reach Core.

### Frames to the charger (`IOcppMessageQueue.FromCore`)

| Frame | Behaviour |
| --- | --- |
| CALL (from Core) | Outbound lane free: take it and return it in `ToCharger`. Busy: queue it and return no action for this frame. There is no outbound queue limit. |
| CALLRESULT / CALLERROR (Core reply to an inbound CALL) | Matches the inbound id: clear the lane, return the reply in `ToCharger`, then hand the inbound lane to the next queued CALL and return that CALL in `ToCore`. No match: log a warning and drop (for example a late reply after a timeout). |
| Unparseable or unknown type | Return unchanged in `ToCharger`. |

Once closed, `FromCharger`, `FromCore`, `Sweep` and later `Close` calls return `OcppQueueActions.None`.

## Timeouts

Timeouts are driven per socket. In `ChargerSocket.Consume`, after calling `IChargerIngress.ConnectAsync` and any credential recheck, the socket starts its sweep loop. When `queue.SweepInterval` is positive, a `PeriodicTimer` ticks at that interval and each tick calls `Apply(session, queue.Sweep())`; a failure is logged and does not stop the loop. `Sweep` checks both lanes:

- Inbound lane busy at least `CallTimeout` (Core never answered): clear it and hand the lane to the next queued inbound CALL, returned in `ToCore` (no error is sent to Core for the timed-out inbound CALL).
- Outbound lane busy at least `CallTimeout` (charger never answered): clear it, return a synthetic `[4,id,"GenericError","Timed out",{}]` in `ToCore` so Core records the failure through its normal CALLERROR path, then hand the lane to the next queued outbound CALL, returned in `ToCharger`.

A late reply for a timed-out call no longer matches the lane id and is logged and dropped.

## Disconnect

`ChargerSocket.EndAsync` removes the connection from `ConnectionRegistry`, calls `queue.Close()` and applies the returned actions, then removes the charger route through `IChargerIngress.DisconnectAsync`. `Close` marks the queue closed, then:

1. Returns a synthetic `[4,id,"GenericError","Error contacting charging station",{}]` in `ToCore` for the in-flight outbound CALL and every queued outbound CALL, in that order.
2. Drops the in-flight and queued inbound CALLs.

The socket forwards the synthetic errors to Core before the route is removed, and the synthetic errors are how Core closes command audit rows. Core keeps no lane state of its own.

## Wiring

`Medinilla.Core.WebApi` and `Medinilla.Monolith` call `AddOcppJSequencing()` after the gateway and transport registrations. `Medinilla.Core.Service` has no sockets and does not call it.

The `Ocpp:Sequencing` section lives in the WebApi and Monolith `appsettings.json`; `Medinilla.Core.Service` has no sequencing settings. See [Gateway](./gateway.md), [Components](./components.md), [Configuration](./configuration.md) and [Message Flows](./message-flows.md).
