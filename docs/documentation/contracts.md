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
`Comms.ConnectionIdentifier` is the WebApi socket's Guid, always set on ingress and delivery;
WebApi drops a delivery whose value is not its own socket's. `ConnectedAtUnixMs` is fixed for the
life of the socket. `Protocol` carries the negotiated subprotocol; `CoreMessageDispatcher` treats
an empty value as `ocpp2.0.1`. `OcppRequest`, `OcppResponse` and `ClientDisconnect` keep their
existing numbers and meaning. New code uses `OcppFrame` and `ClientConnect`; the legacy values
stay until the old hosts are drained.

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

## `comms/QueuedOutboundCall.proto`

```proto
message QueuedOutboundCall {
    string MessageId = 1;
    string Action    = 2;
    bytes  Payload   = 3;
}
```

This is the item stored in a charger's outbound list (`medinilla.ocpp.out.{chargerId}`).

## Envelope usage

| Envelope | Queue | Written by | Read by |
| --- | --- | --- | --- |
| `QueuedMessageRequest` | `medinilla.core.request` | `RedisChargerIngress` | `RedisCoreMessageSource` → `CoreMessageDispatcher` |
| `QueuedMessageResponse` | `medinilla.ws.{instanceId}.response` | `ChargerTransport` | `RedisDeliveryReader` |
| `QueuedOutboundCall` | `medinilla.ocpp.out.{chargerId}` | `RedisOutboundCallQueue` | `RedisOutboundCallQueue` |

## Sequencing flow

- WebApi publishes socket traffic as `ClientConnect`, raw `OcppFrame` or `ClientDisconnect` envelopes.
- Core tracks at most one active CALL message ID per charger and direction in `ICallStateStore`
  (`medinilla.ocpp.active.in.{chargerId}` / `medinilla.ocpp.active.out.{chargerId}`, 100 second TTL).
- An inbound CALL claims the inbound key with `TryActivateInboundAsync`. A second CALL while the key
  is held is rejected with an OCPP `CALLERROR` (`GenericError`, `"Duplicate inbound CALL."`). When
  the reply is handed off successfully the key is released; if sending throws, the key is kept for
  its TTL.
- An outbound `SubmitCallAsync` first verifies the charger location exists, registers the command
  audit row, then enqueues a `QueuedOutboundCall` and pushes the charger id onto
  `medinilla.ocpp.ready` in one transaction.
- On a ready signal, `OcppCallRouter.DispatchReadyAsync` claims the outbound key with a placeholder
  (`claim:{guid}|connectionId`), dequeues the next call, swaps the claim for
  `messageId|connectionId`, records the action in `routing:out:{messageId}`, and sends the CALL.
  Release signals ready again when more calls are queued.
- `OcppCallTimeoutSweeper` runs every 10 seconds, releases active keys older than 90 seconds, marks
  timed-out outbound executions as `"Timed out"`, and re-signals stranded outbound queues.

## Field notes

- `ClientIdentifier` appears on both the envelope and the inner `Comms`. The envelope copy is the routing key; consumers read that one.
- `RoutingKey` exists only on `QueuedMessageRequest`. It tells the CSMS where to send the reply.
- There is no correlation-id or active-lane field on the envelope. Correlation and lane matching both use the OCPP message ID inside `Comms.Payload` and the connection id on `Comms`.

## Wire compatibility

`QueuedMessageRequest` and `QueuedMessageResponse` are not interchangeable. Field 2 is a `string` in one and a `Comms` in the other; both are wire type 2 (length-delimited), so the wire gives no type check. A cross-parse may fail with `InvalidProtocolBufferException` (for example invalid UTF-8 or a nested-message error), but it is not a reliable rejection. Always parse with the type matching the queue.

`OcppFrame`, `ClientConnect` and the extra `Comms` fields are additive and safe for old
readers, but old workers only understand the legacy types. A cut-over needs a
coordinated drain and reconnect that is not implemented here.

The ingress and ready queues are consumed with a destructive `BLPOP`, so a raw frame popped
but not yet admitted is unrecoverable. Timeout handling for that case remains
unresolved.
