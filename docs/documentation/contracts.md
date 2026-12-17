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
    ClientConnect    = 4;
}

message Comms {
    CommsMessageType MessageType          = 1;
    string           ClientIdentifier     = 2;
    bytes            Payload              = 3;
    string           ConnectionIdentifier = 4;
    int64            ConnectedAtUnixMs    = 5;
    string           Protocol             = 6;
}
```

`Comms.Payload` is the raw OCPP-J array as UTF-8 bytes for `OcppFrame`; it has no proto schema.
`Comms.ConnectionIdentifier` is the WebApi socket's Guid, always set on charger envelopes and
delivery; WebApi drops a delivery whose value is not its own socket's. `ConnectedAtUnixMs` is fixed
for the life of the socket. `Protocol` carries the negotiated subprotocol; `CoreMessageDispatcher`
treats an empty value as `ocpp2.0.1`. `OcppRequest`, `OcppResponse` and `ClientDisconnect` keep
their existing numbers and meaning. New code uses `OcppFrame` and `ClientConnect`; the legacy
values stay until the old hosts are retired.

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
connection in gateway memory by `Medinilla.Sequencing`.

## Sequencing flow

- Per-connection sequencing lives at the gateway in `Medinilla.Sequencing`. `AddOcppJSequencing()`
  decorates `IChargerIngress` and `IChargerConnections` and keeps one in-memory lane per direction
  per `(chargerId, connectionId)`: one CALL in flight in each direction, FIFOs with hand-over in
  the same locked step, and no distributed state. Extra inbound CALLs queue up to
  `InboundQueueLimit`; when the inbound queue is full the gateway writes an OCPP `CALLERROR`
  (`GenericError`, `"Inbound queue full."`) straight to the socket and drops the frame. Outbound
  CALLs from Core queue without a length limit.
- The gateway sequencer matches inbound CALLRESULT/CALLERROR replies to the in-flight outbound id
  and outbound replies to the in-flight inbound id. Replies that do not match are logged and
  dropped. A hosted sweeper clears lanes older than `CallTimeout`; an outbound timeout forwards a
  synthetic `[4,id,"GenericError","Timed out",{}]` to Core, and a disconnect forwards the same
  error with `"Error contacting charging station"` for the in-flight and queued outbound CALLs,
  then drops queued inbound CALLs and forwards the disconnect.
- Core handles traffic statelessly through the keyed `IOcppCallRouter` with four methods:
  `HandleFrameAsync`, `HandleConnectAsync`, `HandleDisconnectAsync`, `SubmitCallAsync`. On a CALL
  frame the router observes the charger location before handling the request. Replies, including
  the synthetic CALLERRORs, never touch the location store.
- `SubmitCallAsync` checks the location store (`ChargerNotConnectedException` when absent), opens
  the command audit row, adds the routing-table entry, and sends the CALL through
  `IChargerTransport`. A failure records `"Error contacting charging station"`, removes the
  routing entry and rethrows. The routing table maps `messageId → action` with a 1-hour TTL
  (`OcppSequencing.RoutingEntryTtl`) and is cleaned on reply or failure.
- Replies use the location store's current connection for the charger. Only when the location store
  has no entry do inbound replies fall back to the frame's routing key and connection id.

## Field notes

- `ClientIdentifier` appears on both the envelope and the inner `Comms`. The envelope copy is the routing key; consumers read that one.
- `RoutingKey` exists only on `QueuedMessageRequest`. It tells the CSMS where the reply may go; the location store takes precedence and `RoutingKey` is only a fallback.
- There is no correlation-id or lane field on the envelope. OCPP frames correlate by the OCPP message ID inside `Comms.Payload` and the connection id on `Comms`; the outbound routing table maps the message id to its command action.

## Wire compatibility

`QueuedMessageRequest` and `QueuedMessageResponse` are not interchangeable. Field 2 is a `string` in one and a `Comms` in the other; both are wire type 2 (length-delimited), so the wire gives no type check. A cross-parse may fail with `InvalidProtocolBufferException` (for example invalid UTF-8 or a nested-message error), but it is not a reliable rejection. Always parse with the type matching the queue.

`OcppFrame`, `ClientConnect` and the extra `Comms` fields are additive and safe for old readers,
but old workers only understand the legacy types. A cut-over needs a coordinated migration and
reconnect that is not implemented here.

The work queue is consumed with a destructive `BLPOP`, so a raw frame popped but not yet handled is
unrecoverable. Delivery is at-most-once: delivery items are popped with `BLPOP` before the socket
write and are not retried.
