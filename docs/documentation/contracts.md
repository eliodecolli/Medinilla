---
title: Contracts
description: Proto envelopes carried on the Redis queues.
sidebar_position: 3
---

# Contracts

Project: `Medinilla.Core.SharedContracts`
Proto package: `medinilla.core.SharedContracts.comms`
C# namespace: `Medinilla.Core.SharedContracts.Comms`

## `comms/CommunicationMessage.proto`

```proto
enum CommsMessageType {
    OcppRequest      = 0;
    OcppResponse     = 1;
    ClientDisconnect = 2;
    OcppFrame        = 3;   // CALL, CALLRESULT or CALLERROR
}

message Comms {
    CommsMessageType MessageType          = 1;
    string           ClientIdentifier     = 2;
    bytes            Payload              = 3;
    string           ConnectionIdentifier = 4;
}
```

`Comms.Payload` is the raw OCPP-J array as UTF-8 bytes. It has no proto schema.
`Comms.ConnectionIdentifier` is an opaque per-socket identity; it is empty only
for traffic that predates the field. `OcppRequest`, `OcppResponse` and
`ClientDisconnect` keep their existing numbers and meaning. New code uses
`OcppFrame`; the legacy values stay until the old hosts are drained.

## `comms/QueuedMessage.proto`

```proto
message QueuedMessageRequest {
    string ClientIdentifier = 1;
    string ResponseQueue    = 2;
    Comms  Payload          = 3;
}

message QueuedMessageResponse {
    string ClientIdentifier = 1;
    Comms  Payload          = 2;
}
```

## Envelope usage

| Envelope | Queue | Written by | Read by |
| --- | --- | --- | --- |
| `QueuedMessageRequest` | `medinilla.core.request` | `WebSocketDigestionService` | `CoreInterfaceCommunication` |
| `QueuedMessageResponse` | `medinilla.ws.{instanceId}.response` | `CoreInterfaceCommunication`, `OcppRequestDispatcher` | `RedisSubscriptionReceiver` |

## Proposed flow (not implemented)

This section describes the M1 contract only. The running host still uses the
legacy message types and its in-memory queues; no admission, timeout or recovery
behaviour is implemented yet.

- WebApi publishes an unchanged raw `OcppFrame`.
- Core tracks at most one active CALL message ID per charger and direction.
- A CALL for a charger and direction with no active ID claims that lane and is
  executed.
- A CALL whose message ID equals the active ID is also executed. Duplicates are
  intentionally permitted; the contract does not promise idempotent execution.
- Every other CALL waits in that lane's queue.
- When the active CALL finishes, Core sets the message ID of the CALL at the head
  of the queue as the successor active ID and requeues that item for execution
  in a single step.
- Direction comes from `ResponseQueue`: a non-empty queue means inbound (the
  reply goes back to the originating instance), while an empty queue means
  outbound (dispatch resolves the current route). Reply handling and the
  addressing convention are unchanged.

## Field notes

- `ClientIdentifier` appears on both the envelope and the inner `Comms`. The envelope copy is the routing key; consumers read that one.
- `ResponseQueue` exists only on `QueuedMessageRequest`. It tells the CSMS where to send the reply.
- There is no correlation-id or active-lane field on the envelope. Correlation and lane matching both use the OCPP message ID inside `Comms.Payload`.

## Wire compatibility

`QueuedMessageRequest` and `QueuedMessageResponse` are not interchangeable. Field 2 is a `string` in one and a `Comms` in the other; both are wire type 2, so a cross-parse fails silently rather than erroring. Always parse with the type matching the queue.

`OcppFrame` and `Comms.ConnectionIdentifier` are additive and safe for old
readers, but old workers only understand the legacy types. A cut-over needs a
coordinated drain and reconnect that is not implemented here.

The request queue is consumed with a destructive `BLPOP`, so a raw frame popped
but not yet admitted is unrecoverable. Timeout handling for that case remains
unresolved.
