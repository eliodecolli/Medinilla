---
title: Sequencing
description: Per-socket OCPP-J call sequencing at the gateway.
sidebar_position: 8
---

# Sequencing

Project: `Medinilla.Sequencing` (`src/Core/Medinilla.Sequencing`)

Sequencing is a per-socket rule: one CALL in flight per direction on each socket. Each gateway `ChargerSocket` owns one `IOcppMessageQueue` instance (`OcppJMessageQueue`) and its state lives in memory with the socket. The queue only returns what to send to Core and what to write to the charger (`OcppQueueActions`); the socket performs all I/O. Core is stateless about sequencing.

OCPP-J framing (`[2,id,action,payload]`, `[3,id,payload]`, `[4,id,code,desc,details]`) and the one-in-flight rule are the same in OCPP 1.6J and 2.0.1. The library only reads the message type and message id, so it is protocol-version agnostic.

## Entry point

`ServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddOcppJSequencing(
    this IServiceCollection services,
    Action<OcppJSequencingOptions>? configure = null)
```

`AddOcppJSequencing()` registers a transient `IOcppMessageQueue` mapped to `OcppJMessageQueue`, so each gateway `ChargerSocket` gets its own queue. It also registers `TimeProvider.System` when no `TimeProvider` is registered, binds `Ocpp:Sequencing` to `OcppJSequencingOptions` when an `IConfiguration` is available, and applies the optional `configure` delegate after configuration binding. It does nothing else: it does not replace other registrations, register a hosted service, or check for other registrations.

A gateway host without `AddOcppJSequencing()` fails at startup because `ChargerSocket` depends on `IOcppMessageQueue` and cannot be resolved.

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
| `InboundQueueLimit` | 3 | Max queued inbound CALLs per socket, not counting the one in flight. |
| `CallTimeout` | 90 seconds (`00:01:30`) | How long an inbound or outbound lane may stay busy before `Sweep` clears it. |
| `SweepInterval` | 5 seconds (`00:00:05`) | How often the socket's sweep timer calls `Sweep`. A non-positive value disables the timer. |

## Per-socket state

State lives inside each socket's `OcppJMessageQueue` instance. Under one lock it holds:

- inbound id and when it was set; inbound FIFO of raw frames
- outbound id and when it was set; outbound FIFO of raw frames
- a closed flag

Decisions are made under the lock; I/O is performed by the socket outside the queue. When a lane frees and its queue is not empty, the head is popped and the lane's id is set to it in the same locked step (hand-over). The frame is returned in `OcppQueueActions` for the socket to send. A lane is never free while its queue has items, so nothing can overtake a queued call.

## Flows

`OcppQueueActions` carries two lists: `ToCore` frames the socket forwards through `IChargerIngress.FrameAsync`, and `ToCharger` frames the socket writes to the WebSocket.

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

Once closed, `FromCharger`, `FromCore` and `Sweep` return `OcppQueueActions.None`.

## Timeouts

Timeouts are driven per socket. After `ConnectAsync`, `ChargerSocket` starts a `PeriodicTimer` for `SweepInterval` (when positive) and calls `Apply(session, queue.Sweep())` on each tick. `Sweep` checks both lanes:

- Inbound lane busy longer than `CallTimeout` (Core never answered): clear it and hand the lane to the next queued inbound CALL, returned in `ToCore` (no error is sent to Core for the timed-out inbound CALL).
- Outbound lane busy longer than `CallTimeout` (charger never answered): clear it, return a synthetic `[4,id,"GenericError","Timed out",{}]` in `ToCore` so Core records the failure through its normal CALLERROR path, then hand the lane to the next queued outbound CALL, returned in `ToCharger`.

A late reply for a timed-out call no longer matches the lane id and is logged and dropped.

## Disconnect

`ChargerSocket.EndAsync` calls `queue.Close()` and applies the returned actions before sending the disconnect to Core through `IChargerIngress.DisconnectAsync`. `Close` marks the queue closed, then:

1. Returns a synthetic `[4,id,"GenericError","Error contacting charging station",{}]` in `ToCore` for the in-flight outbound CALL and every queued outbound CALL.
2. Drops the in-flight and queued inbound CALLs.

The socket forwards the synthetic errors to Core before the disconnect, and the synthetic errors are how Core closes command audit rows. Core keeps no lane state of its own.

## Wiring

`Medinilla.Core.WebApi` and `Medinilla.Monolith` call `AddOcppJSequencing()` after the gateway and transport registrations. `Medinilla.Core.Service` has no sockets and does not call it.

The `Ocpp:Sequencing` section lives in the WebApi and Monolith `appsettings.json`; `Medinilla.Core.Service` has no sequencing settings. See [Components](./components.md), [Configuration](./configuration.md) and [Message Flows](./message-flows.md).
