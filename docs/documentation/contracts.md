---
title: Contracts
description: Proto envelopes carried on the Redis queues.
sidebar_position: 4
---

# Contracts

Project: `Medinilla.Transport.Redis` (protos in `Protos/comms/`)
Proto package: `medinilla.core.SharedContracts.comms`
C# namespace: `Medinilla.Transport.Redis.Comms`

## `comms/CommunicationMessage.proto`

```proto
enum CommsMessageType {
    OcppRequest      = 0;   // legacy, not dispatched
    OcppResponse     = 1;   // legacy, not dispatched
    ClientDisconnect = 2;
    OcppFrame        = 3;   // CALL, CALLRESULT or CALLERROR
    reserved 4;
    reserved "ClientConnect";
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

`Comms.Payload` is the raw OCPP-J array as UTF-8 bytes for `OcppFrame`; it has no proto
schema. `ClientDisconnect` carries an empty payload. OCPP 2.0.1 and OCPP 1.6J frames both use
`OcppFrame`.

`Comms.ConnectionIdentifier` is the WebApi socket's Guid, always set on charger envelopes and
delivery. The gateway's `ConnectionRegistry` drops a delivery whose charger has no connection or
whose connection id is not the charger's latest registered connection.

`Comms.Protocol` carries the negotiated subprotocol (`ocpp2.0.1` or `ocpp1.6`).
`RedisChargerIngress` sets it on work-queue envelopes; `ChargerTransport` leaves it empty on
delivery envelopes. `CoreMessageDispatcher` selects `RedisCredentialRequestHandler` for credential
requests and `KeyLoginReportHandler` for login reports before `OcppCommsHandler` handles a `Comms`
payload; `OcppCommsHandler` logs and drops an envelope whose protocol is empty or has no registered
router. There is no default router.

| Value | Name | Behaviour |
| --- | --- | --- |
| 0 | `OcppRequest` | Legacy type; `OcppCommsHandler` logs and drops it |
| 1 | `OcppResponse` | Legacy type; `OcppCommsHandler` logs and drops it |
| 2 | `ClientDisconnect` | Published by `RedisChargerIngress.DisconnectAsync` with an empty payload; `OcppCommsHandler` dispatches it to `IOcppCallRouter.HandleDisconnectAsync` |
| 3 | `OcppFrame` | Every OCPP-J CALL, CALLRESULT or CALLERROR |
| 4 | Reserved | Was `ClientConnect`; `OcppCommsHandler` logs a warning and drops it if an old gateway sends it and the protocol resolves |

## `comms/QueuedMessage.proto`

```proto
message QueuedMessageRequest {
    string ClientIdentifier = 1;
    string RoutingKey       = 2;
    Comms  Payload          = 3;
    ChargerCredentialRequest CredentialRequest = 4;
    ChargerKeyLoginReport    KeyLoginReport    = 5;
}

message QueuedMessageResponse {
    string ClientIdentifier = 1;
    Comms  Payload          = 2;
    ChargerCredentialReply CredentialReply = 3;
}
```

`QueuedMessageRequest` carries one of three kinds of work:

- `Payload`: a `Comms` envelope with an OCPP frame or a disconnect.
- `CredentialRequest`: a gateway lookup for a charger credential. `RedisCredentialRequestHandler`
  looks it up through `IChargerCredentialSource`, writes the cache on `Found`, and publishes a
  `QueuedMessageResponse` with `CredentialReply` on the request's `RoutingKey`.
- `KeyLoginReport`: a pending-key login report. `KeyLoginReportHandler` calls
  `IChargerCredentialRotationService.PromotePendingKeyAsync(ClientIdentifier, KeyVersion)`; there is no
  reply. A missing rotation service is logged as an error by `CoreMessageDispatcher`.

`CoreMessageDispatcher` checks `CredentialRequest` first, then `KeyLoginReport`, then selects
`OcppCommsHandler` for `Payload`.
`QueuedMessageResponse` carries either a `Payload` delivery or a `CredentialReply`.
`RedisDeliveryReader` handles `CredentialReply` first and completes the pending request matched by
`RequestId`; it sends nothing to a charger. Otherwise it requires `Payload` and forwards it to
`IChargerConnections`.

`QueuedMessageRequest.RoutingKey` is the publishing WebApi instance's delivery channel
(`medinilla.ws.{instanceId}.response`). Credential replies are published directly to it. A
`QueuedMessageResponse` has no routing key; the delivery list it is read from selects the gateway.

## `comms/Credential.proto`

```proto
message ChargerCredentialRecord {
    int32  Version           = 1;
    bool   Revoked           = 2;
    bytes  Salt              = 3;
    bytes  Hash              = 4;
    int32  Iterations        = 5;
    int32  KeyVersion        = 6;
    int32  PendingKeyVersion = 7;
    bytes  PendingSalt       = 8;
    bytes  PendingHash       = 9;
    int32  PendingIterations = 10;
}

enum CredentialLookupStatus {
    Found       = 0;
    Unknown     = 1;
    Unavailable = 2;
}

message ChargerCredentialRequest {
    string RequestId = 1;
    bool   Refresh   = 2;
}

message ChargerCredentialReply {
    string                RequestId = 1;
    CredentialLookupStatus Status   = 2;
    ChargerCredentialRecord Record  = 3;
}

message ChargerCredentialDisconnect {
    string ClientIdentifier = 1;
    bool   Revoked          = 2;
    int32  KeyVersion       = 3;
}

message ChargerKeyLoginReport {
    int32 KeyVersion = 1;
}
```

- `ChargerCredentialRecord` holds the current key's hash fields (`Salt`, `Hash`, `Iterations`) and
  the optional pending rotation fields (`PendingKeyVersion`, `PendingSalt`, `PendingHash`,
  `PendingIterations`). The pending fields are unset (`PendingKeyVersion = 0`, empty bytes) when no
  rotation is pending. On decode, `KeyVersion` falls back to `Version` when 0. The same record is
  stored in the Redis cache field `r`; see [Charger Authentication](./charger-authentication.md#credential-lookup-and-the-redis-cache).
- `CredentialLookupStatus` is `Found` (0), `Unknown` (1) or `Unavailable` (2).
- `ChargerCredentialRequest.RequestId` correlates the reply. The gateway sets `Refresh` to skip its
  Redis cache and ask Core.
- `ChargerCredentialReply.Record` is set only when `Status` is `Found` and a record exists. A
  delivery reader matches the reply to the waiting request by `RequestId`.
- `ChargerCredentialDisconnect` is published as raw protobuf on the Redis pub/sub channel
  `medinilla.ocpp.credential.disconnect`. The gateway subscriber closes the charger's sockets with
  `Credential revoked` when `Revoked` is true. Otherwise it closes sockets with no stored key version
  or a stored key version lower than `KeyVersion` with `Credential changed`; `KeyVersion <= 0` closes
  all of the charger's sockets. See [Charger Authentication](./charger-authentication.md#live-connections).
- `ChargerKeyLoginReport` is carried in `QueuedMessageRequest.KeyLoginReport` and reports the key
  version that logged in. It has no reply; see [Charger Authentication](./charger-authentication.md#key-rotation-ocpp-16).

## Envelope usage

| Envelope | Queue | Written by | Read by |
| --- | --- | --- | --- |
| `QueuedMessageRequest` | `medinilla.core.request` (work queue, `RedisTransportOptions.WorkQueue`) | `RedisChargerIngress` (`Payload`), `RedisChargerCredentialSource` (`CredentialRequest`), `RedisChargerCredentialLoginReporter` (`KeyLoginReport`) | `RedisWorkQueueWorker` → `CoreMessageDispatcher` |
| `QueuedMessageResponse` | `medinilla.ws.{instanceId}.response` (`IInstanceIdentifier.RoutingKey`) | `ChargerTransport` (`Payload`), `RedisCredentialRequestHandler` (`CredentialReply`) | `RedisDeliveryReader` |

The work queue is one shared list. Each gateway instance has its own delivery list; see
[Instance Identity](./instance-identity.md) and [Configuration](./configuration.md). Outbound CSMS
calls do not travel on the work queue: `OcppCallRouter.SubmitCallAsync` sends them directly through
`IChargerTransport` to the delivery list. Queued outbound calls are held per socket in gateway memory
by the socket's `OcppJMessageQueue` (`Medinilla.Sequencing`).

## Sequencing flow

- At the gateway, each `ChargerSocket` owns one transient `IOcppMessageQueue` (`OcppJMessageQueue`,
  registered by `AddOcppJSequencing()`). The queue keeps one CALL in flight per direction and one
  FIFO per direction with hand-over in the same locked step, with no distributed state. It returns
  `OcppQueueActions` (`ToCore` frames for the ingress, `ToCharger` frames for the socket) and does no
  I/O. Extra inbound CALLs queue up to `InboundQueueLimit`; when full the queue returns an OCPP
  `CALLERROR` (`GenericError`, `"Inbound queue full."`) in `ToCharger` and drops the frame. Outbound
  CALLs from Core queue without a length limit. Unmatched replies are logged and dropped. An
  outbound timeout and a disconnect produce synthetic `CALLERROR`s (`"Timed out"` and `"Error
  contacting charging station"`). See [Sequencing](./sequencing.md).
- Core handles traffic statelessly through the keyed `IOcppCallRouter`. It has four methods:
  `HandleFrameAsync`, `HandleDisconnectAsync`, `EnsureReachableAsync` and `SubmitCallAsync`.
  `HandleDisconnectAsync` does nothing: a disconnect does not change the charger's registration.
  On a CALL frame `HandleFrameAsync` validates, executes the action and sends the reply using the
  route table, falling back to the frame's routing key and connection id with the router's own
  protocol only when the table has no entry. Replies, including synthetic CALLERRORs, never write the
  route table. `SubmitCallAsync` reads the route table (`ChargerNotConnectedException` when absent),
  refuses a route whose protocol differs from the router profile (records the failure and throws
  `OcppProtocolNotSupportedException`), opens the command audit row, adds the routing-table entry and
  sends the CALL through `IChargerTransport`. A failure records `"Error contacting charging station"`,
  removes the routing entry and rethrows. `EnsureReachableAsync` performs the same route and protocol
  check without sending. See [CSMS Service](./csms-service.md) and [Routing Table](./routing-table.md).
- The routing table maps `messageId → action` with a 1-hour TTL
  (`OcppSequencing.RoutingEntryTtl`) and is cleaned on reply or failure.
- The gateway owns the route key `medinilla.ocpp.route.{chargerId}`
  (`routingKey|connectionId|protocol`, 90-second TTL `OcppSequencing.RouteTtl`, refreshed every 30
  seconds `OcppSequencing.RouteRefreshInterval`) and Core only reads it. A value that does not split
  at the last two `|` into three non-empty parts counts as no route.

## Field notes

- `ClientIdentifier` appears on both the envelope and the inner `Comms`. Consumers read the envelope
  copy; credential-only requests and replies have only that copy.
- `RoutingKey` exists only on `QueuedMessageRequest`. Credential replies are published directly to
  it. For OCPP replies the route table takes precedence and `RoutingKey` is only the fallback when
  the table has no entry. A `KeyLoginReport` has no reply.
- There is no correlation-id or lane field on the envelope. OCPP frames correlate by the OCPP message
  ID inside `Comms.Payload` and the connection id on `Comms`; the outbound routing table maps the
  message id to its command action. Credential requests and replies correlate by `RequestId`.

## Wire compatibility

`QueuedMessageRequest` and `QueuedMessageResponse` are not interchangeable. Field 2 is a `string` in
one and a `Comms` in the other, and field 3 is a `Comms` in the request and a
`ChargerCredentialReply` in the response. All are wire type 2 (length-delimited), so the wire gives
no type check. A cross-parse may fail with `InvalidProtocolBufferException` (for example invalid
UTF-8 or a nested-message error), but it is not a reliable rejection. Always parse with the type
matching the queue.

`OcppFrame`, `Protocol` and the credential fields are additive; proto3 readers
ignore unknown fields. Field 5 of `Comms` is reserved. A reader that only understands the legacy
message types does not dispatch `OcppFrame`, and no mixed-version conversion layer exists.

The work queue and delivery lists are consumed with a destructive `BLPOP`. A work queue frame popped
but not yet handled is unrecoverable. Delivery is at-most-once: delivery items are popped before the
socket write and are not retried. See [Transport](./transport.md#redis-implementations) and
[Redis Delivery](./redis-delivery.md).
