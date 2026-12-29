---
title: Contracts
description: Proto envelopes carried on the Redis queues.
sidebar_position: 4
---

# Contracts

Project: `Medinilla.Transport.Redis` (protos in `Protos/comms/`)
Proto package: `medinilla.core.SharedContracts.comms` (unchanged wire name)
C# namespace: `Medinilla.Transport.Redis.Comms`

## `comms/CommunicationMessage.proto`

```proto
enum CommsMessageType {
    OcppRequest      = 0;   // legacy
    OcppResponse     = 1;   // legacy
    ClientDisconnect = 2;
    OcppFrame        = 3;   // CALL, CALLRESULT or CALLERROR
    ClientConnect    = 4;   // unused; accepted from old gateways and ignored by Core
}

message Comms {
    CommsMessageType MessageType          = 1;
    string           ClientIdentifier     = 2;
    bytes            Payload              = 3;
    string           ConnectionIdentifier = 4;
    reserved 5;
    string           Protocol             = 6;
}
```

`Comms.Payload` is the raw OCPP-J array as UTF-8 bytes for `OcppFrame`; it has no proto schema.
`Comms.ConnectionIdentifier` is the WebApi socket's Guid, always set on charger envelopes and
delivery; WebApi drops a delivery whose value is not its own socket's. Field 5 is reserved.
`Protocol` carries the negotiated subprotocol (`ocpp2.0.1` or `ocpp1.6`). `CoreMessageDispatcher`
logs and drops an envelope whose protocol is empty or has no registered router; there is no default.
`OcppRequest`, `OcppResponse` and `ClientDisconnect` keep their existing numbers and
meaning. New code uses `OcppFrame`; `ClientConnect` is unused (the gateway no longer sends it and
Core ignores it from old gateways), and the legacy values stay until the old hosts are retired.

## `comms/QueuedMessage.proto`

```proto
message QueuedMessageRequest {
    string ClientIdentifier = 1;
    string RoutingKey       = 2;
    Comms  Payload          = 3;
}

message QueuedMessageResponse {
    string ClientIdentifier = 1;
    Comms  Payload          = 2;
}
```

`QueuedMessageRequest.RoutingKey` is the publishing WebApi instance's delivery channel
(`medinilla.ws.{instanceId}.response`).

## Envelope usage

| Envelope | Queue | Written by | Read by |
| --- | --- | --- | --- |
| `QueuedMessageRequest` | `medinilla.core.request` (work queue) | `RedisChargerIngress` | `RedisCoreMessageSource` → `CoreMessageDispatcher` |
| `QueuedMessageResponse` | `medinilla.ws.{instanceId}.response` | `ChargerTransport` | `RedisDeliveryReader` |

The work queue was renamed from the old ingress name; the list name `medinilla.core.request` is
unchanged. Outbound CSMS calls do not travel on the work queue: `SubmitCallAsync` sends them
directly through `IChargerTransport` to the delivery list. Queued outbound calls are held per
socket in gateway memory by the socket's `OcppJMessageQueue` (`Medinilla.Sequencing`).

## Sequencing flow

- Per-socket sequencing lives at the gateway in `Medinilla.Sequencing`. `AddOcppJSequencing()`
  registers a transient `IOcppMessageQueue` (`OcppJMessageQueue`), and each `ChargerSocket` owns one
  queue during its lifetime: charger frames go through `FromCharger`, deliveries from Core through
  `FromCore`, a timer calls `Sweep`, and `Close` runs before the disconnect is sent to Core. The
  queue returns `OcppQueueActions` (`ToCore` frames to send through the ingress, `ToCharger` frames
  to write to the socket); it performs no I/O. Each queue keeps one in-memory lane per direction:
  one CALL in flight in each direction and FIFOs with hand-over in the same locked step, with no
  distributed state. Extra inbound CALLs queue up to `InboundQueueLimit`; when full the queue
  returns an OCPP `CALLERROR` (`GenericError`, `"Inbound queue full."`) in `ToCharger` for the
  socket to write and drops the frame. Outbound CALLs from Core queue without a length limit.
- The queue matches inbound CALLRESULT/CALLERROR replies to the in-flight outbound id and
  outbound replies to the in-flight inbound id. Replies that do not match are logged and dropped.
  A timed-out inbound lane hands over the next buffered inbound CALL to Core. A timed-out outbound
  lane returns a synthetic `[4,id,"GenericError","Timed out",{}]` in `ToCore` and the next buffered
  outbound CALL in `ToCharger`. `Close` returns `[4,id,"GenericError","Error contacting charging
  station",{}]` in `ToCore` for the in-flight and queued outbound CALLs and drops the in-flight
  and queued inbound CALLs.
- Core handles traffic statelessly through the keyed `IOcppCallRouter` with three methods:
  `HandleFrameAsync`, `HandleDisconnectAsync`, `SubmitCallAsync`. On a CALL frame the router
  validates, executes the action and sends the reply using the route table, falling back to the
  frame's routing key and connection id. Replies, including the synthetic CALLERRORs, never write
  the route table. `HandleDisconnectAsync` does nothing: a disconnect does not change the charger's
  registration, and `connected` comes from the route table.
- `SubmitCallAsync` reads the route table (`ChargerNotConnectedException` when absent), refuses a
  route whose protocol differs from the router profile (records the failure and throws
  `OcppProtocolNotSupportedException`), opens the command audit row, adds the routing-table entry,
  and sends the CALL through `IChargerTransport`. A failure records `"Error contacting charging station"`, removes the
  routing entry and rethrows. The routing table maps `messageId → action` with a 1-hour TTL
  (`OcppSequencing.RoutingEntryTtl`) and is cleaned on reply or failure.
- The gateway owns the route key `medinilla.ocpp.route.{chargerId}`
  (`routingKey|connectionId|protocol`, 90-second TTL, refreshed every 30 seconds) and Core only reads
  it. Values that do not parse as three non-empty parts count as no route. Replies use the route
  table's current route for the charger; only when the table has no entry do replies to inbound CALLs
  fall back to the frame's routing key and connection id, with the router's own protocol.

## Field notes

- `ClientIdentifier` appears on both the envelope and the inner `Comms`. The envelope copy is the routing key; consumers read that one.
- `RoutingKey` exists only on `QueuedMessageRequest`. It tells the CSMS where the reply may go; the route table takes precedence and `RoutingKey` is only a fallback.
- There is no correlation-id or lane field on the envelope. OCPP frames correlate by the OCPP message ID inside `Comms.Payload` and the connection id on `Comms`; the outbound routing table maps the message id to its command action.

## Wire compatibility

`QueuedMessageRequest` and `QueuedMessageResponse` are not interchangeable. Field 2 is a `string` in one and a `Comms` in the other; both are wire type 2 (length-delimited), so the wire gives no type check. A cross-parse may fail with `InvalidProtocolBufferException` (for example invalid UTF-8 or a nested-message error), but it is not a reliable rejection. Always parse with the type matching the queue.

`OcppFrame`, `ClientConnect` and the extra `Comms` fields are additive and safe for old readers,
and the removed field 5 is reserved so old payloads still parse, but old workers only understand
the legacy types. A cut-over needs a coordinated migration and reconnect that is not implemented
here.

The work queue is consumed with a destructive `BLPOP`, so a raw frame popped but not yet handled is
unrecoverable. Delivery is at-most-once: delivery items are popped with `BLPOP` before the socket
write and are not retried.
