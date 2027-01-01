---
title: Message Flows
description: Step-by-step sequences for each direction.
sidebar_position: 10
---

# Message Flows

## Connection setup

| # | Component | Action |
| --- | --- | --- |
| 1 | `GatewayEndpointExtensions.MapOcppWebSocketGateway` | Accepts `GET /ws/{clientIdentifier}`, validates WebSocket and identifier, runs `IChargerAuthenticator` before the upgrade (Basic credentials by default; see [Charger Authentication](./charger-authentication.md)), and picks the first protocol in `GatewayOptions.Protocols` that the charger offered. Without a match, or with no offer, the handshake completes without a `Sec-WebSocket-Protocol` header, the socket is closed with `ProtocolError`, and no session is created |
| 2 | `ChargerSocket.Consume` | Creates `ChargerSession(ChargerId, ConnectionId, Protocol)` with the negotiated subprotocol |
| 3 | `ConnectionRegistry.Register` | Registers the socket for the charger before the route is registered (last registration wins) |
| 4 | `ChargerSocket.Consume` | Calls `IChargerIngress.ConnectAsync(session)` |
| 5 | `RedisChargerIngress.ConnectAsync` | Registers `ChargerRoute(IInstanceIdentifier.RoutingKey, session.ConnectionId, session.Protocol)` through `IChargerRouteTable.RegisterAsync`, writing `medinilla.ocpp.route.{chargerId}` as `routingKey\|connectionId\|protocol` with a 90-second TTL, and calls `GatewayRouteKeeper.Track`. No connect message is published. In-process, `InProcessChargerIngress` registers `ChargerRoute(InProcessTransport.RoutingKey, session.ConnectionId, session.Protocol)` in `InMemoryChargerRouteTable` |
| 6 | `ChargerSocket.Consume` | For an authenticated connection with a credential version, rechecks `IChargerCredentialSource` immediately and then every 5 minutes; a revoked record or removed charger closes the socket, as does a record whose effective and pending key versions both differ from the authenticated version. A connection authenticated with the pending key stays open during rotation. See [Charger Authentication](./charger-authentication.md#live-connections) |
| 7 | `ChargerSocket.Consume` | Starts the sweep loop: a `PeriodicTimer` for `queue.SweepInterval` calls `Apply(session, queue.Sweep())` (disabled when the interval is not positive) |
| 8 | `ChargerSocket.Consume` | Enters the receive loop, passing each frame through `queue.FromCharger(frame)` and applying the returned actions: `ToCore` frames through `IChargerIngress.FrameAsync` first, then `ToCharger` frames written to the socket |

On the core side no connect message arrives: Core reads the route key when addressing an outbound call or reply. `GatewayRouteKeeper` refreshes each tracked route every 30 seconds (`OcppSequencing.RouteRefreshInterval`); Core keeps no lane state. Each socket owns its queue.

## Charger-initiated call

```
charger ──[2,"req-1","BootNotification",{}]──► ChargerSocket
                                                 │ queue.FromCharger
                                                 │  inbound CALL: lane free -> ToCore
                                                 │  busy -> buffer, or queue full ->
                                                 │    ToCharger CALLERROR GenericError
                                                 │    "Inbound queue full." -> socket
                                                 │ Apply: ToCore frames -> IChargerIngress.FrameAsync
                                                 ▼
                    RPUSH medinilla.core.request  (QueuedMessageRequest)
                      ClientIdentifier = charger
                      RoutingKey       = medinilla.ws.a1b2c3d4.response
                      Payload.MessageType = OcppFrame
                      Payload.ConnectionIdentifier = <socket guid>
                      Payload.Protocol = negotiated subprotocol
                                                 │ BLPOP medinilla.core.request
                                                 ▼
                                    RedisWorkQueueWorker
                                      Task.Run -> CoreMessageDispatcher.DispatchAsync
                                        OcppCommsHandler
                                          keyed IOcppCallRouter for Payload.Protocol
                                            validate -> action executes -> reply bytes
                                                 │
                                    OcppCallRouter reply routing
                                      route table route, else frame routing key + connId
                                    ChargerTransport.SendAsync
                    RPUSH medinilla.ws.a1b2c3d4.response  (QueuedMessageResponse)
                      Payload.MessageType = OcppFrame
                      Payload.ConnectionIdentifier = <route connection guid>
                                                 │ BLPOP
                                                 ▼
                                    RedisDeliveryWorker -> RedisDeliveryReader
                                      IChargerConnections.SendAsync(charger, connId, frame)
                                                 │ ConnectionRegistry -> ChargerSocket.WriteAsync
                                                 │   queue.FromCore
                                                 │   reply matches inbound id -> ToCharger reply,
                                                 │   hand over next buffered inbound CALL -> ToCore
                                                 ▼
                                    ChargerSocket applies actions (writes ToCharger)
                                                 │
charger ◄─[3,"req-1",{}]─────────────────────────┘
```

If the inbound lane is busy, the socket's queue holds the CALL in its inbound FIFO. It accepts up to `InboundQueueLimit` queued CALLs (default 3, not counting the one in flight). When the queue is full it returns `CALLERROR` (`GenericError`, `"Inbound queue full."`) in `ToCharger`; the socket writes it straight back to the charger and the frame is dropped; it never reaches Core. When Core's reply to the in-flight CALL arrives through `FromCore`, the queue clears the lane, returns the reply in `ToCharger`, and hands the lane to the next queued CALL, returned in `ToCore`, in the same locked step.

The reply is sent directly and never goes through the work queue. Its destination is the route table's current route for the charger; only when the table has no entry does it fall back to the frame's routing key and connection id. Core never writes the route table from replies.

## CSMS-initiated call

```
gRPC command
  MedinillaGrpc
    SetVariables / GetVariables / GetBaseReport
      -> keyed IOcppCallRouter (ocpp2.0.1) -> SubmitCallAsync
    RequestStartTransaction / RequestStopTransaction / Reset
      -> IChargerCommandService
           IChargerRouteTable.GetAsync(chargerId) ── null -> ChargerNotConnectedException
           keyed IChargerOperations for route.Protocol ── none -> OcppProtocolNotSupportedException
           (start issues the token after resolving operations)
           -> keyed IOcppCallRouter (route protocol) -> SubmitCallAsync
  Ocpp16Grpc
    GetConfiguration / ChangeConfiguration / UnlockConnector /
    ChangeAvailability / ClearCache / RotateAuthorizationKey
      -> IOcpp16ConfigurationOperations -> keyed IOcppCallRouter (ocpp1.6) -> SubmitCallAsync
        │
        ▼
SubmitCallAsync
   route protocol != router profile -> audit failed, OcppProtocolNotSupportedException
   ICommandExecutionService.RegisterExecution(chargerId, messageId, action)
   BaseOcppRoutingTable.Add(messageId, action)   (TTL 1 hour)
   ChargerTransport.SendAsync(chargerId, route, ...)
        │
        ▼
RPUSH medinilla.ws.a1b2c3d4.response  (QueuedMessageResponse, OcppFrame CALL)
        │
        ▼
RedisDeliveryWorker -> RedisDeliveryReader ──► IChargerConnections.SendAsync
        │                                        ConnectionRegistry -> ChargerSocket.WriteAsync
        │  queue.FromCore
        │    outbound CALL: lane free -> ToCharger send
        │                    busy -> buffer and accept
        ▼
ChargerSocket writes ToCharger frames
        │
charger ◄─[2,"out-1","GetVariables",{}]
        │
charger ──[3,"out-1",{}]──► ChargerSocket -> queue.FromCharger
        │  CALLRESULT/CALLERROR matches outbound id:
        │    ToCore reply, hand over next buffered outbound CALL -> ToCharger
        │  no match: log and drop
        ▼
Apply -> IChargerIngress.FrameAsync (RedisChargerIngress publishes OcppFrame to medinilla.core.request)
        │
        ▼
RedisWorkQueueWorker -> CoreMessageDispatcher -> OcppCommsHandler -> keyed IOcppCallRouter.HandleFrameAsync
   OcppCallRouter.HandleOutboundReplyAsync:
     BaseOcppRoutingTable.TryGetValue(messageId) -> action; missing -> log and return
     BaseOcppRoutingTable.Remove(messageId)
     CALLRESULT: commandFactory.GetCommand(action)
       missing -> audit failed "Action <action> is not implemented on our end."
       HandleResponse -> ExecutionOutcome
         throws -> audit failed "Error while handling charger response."
     CALLERROR: commandFactory.GetCommand(action)
       command != null -> command.HandleError(chargerId, error) (exceptions logged)
       HidesErrorText -> ErrorMessage = error.ErrorCode, else error.ErrorDescription
     ICommandExecutionService.SetExecutionResult(chargerId, ExecutionResult{...})
```

`SubmitCallAsync` sends directly through `IChargerTransport` and opens the audit row; there is no outbound work-queue envelope. With the in-process transport, `InProcessChargerTransport.SendAsync` calls `IChargerConnections.SendAsync` directly. Before sending, `SubmitCallAsync` reads the route; a missing route throws `ChargerNotConnectedException` without an audit row, and a route whose protocol differs from the router profile records the command as failed and throws `OcppProtocolNotSupportedException`. Queued outbound CALLs stay in the socket's queue in gateway memory. The router closes the audit row when the reply arrives, using the command's `ExecutionOutcome` for a CALLRESULT and calling `HandleError` for a CALLERROR. If the routing-table add or the transport send fails, `SubmitCallAsync` records `"Error contacting charging station"`, removes any routing entry and rethrows. `Ocpp16Grpc.ListStoredConfiguration` reads the database and does not call the router. See [Command audit](#command-audit) below.

## Offline charger

| # | Component | Action |
| --- | --- | --- |
| 1 | `MedinillaGrpc` → `IChargerCommandService` (start, stop, reset) or keyed `IOcppCallRouter` (2.0.1 variables, base report); `Ocpp16Grpc` → `IOcpp16ConfigurationOperations` (get/change configuration, clear cache, availability, unlock, rotate) | `IChargerRouteTable.GetAsync` returns `null`. `ListStoredConfiguration` reads stored rows without a route |
| 2 | `ChargerCommandService.ResolveOperationsAsync`, `OcppCallRouter.GetSupportedRouteAsync` (via `SubmitCallAsync` or `EnsureReachableAsync`), or `IOcpp16ConfigurationOperations` | Throws `ChargerNotConnectedException`; no start token is issued, no audit row is opened and nothing is sent. An unsuccessful 1.6 `ChangeConfiguration` removes its pending change; rotation checks reachability before storing a pending key |
| 3 | `MedinillaGrpc` and `Ocpp16Grpc` | Returns `Error` carrying an OCPP `CALLERROR` (`GenericError`, `NotConnected:` prefix) |

A failure after the audit row is opened closes the row with `Error = true` and `ErrorMessage = "Error contacting charging station"`: a routing-table add or transport send failure in `SubmitCallAsync` sets the result, removes the routing entry and rethrows. A protocol mismatch in `GetSupportedRouteAsync` also closes the row with the protocol error message. An outbound call that was sent and is later timed out or cut off by a disconnect is closed by the socket's synthetic CALLERROR described below.

## Command audit

Every CSMS → charger call is audited via `ICommandExecutionService`, keyed by `MessageId`.

| Phase | Component | Call | Row state |
| --- | --- | --- | --- |
| Dispatch | `OcppCallRouter.SubmitCallAsync` | `RegisterExecution(chargerId, messageId, action)` | `Completed = false`, `Error = false` |
| Protocol mismatch | `OcppCallRouter.GetSupportedRouteAsync` | `RegisterExecution`, then `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage=<message naming both protocols>})` | `Completed = true`, `Error = true` |
| Send/routing failure | `OcppCallRouter.SubmitCallAsync` (`catch` arm on routing-table add or transport send) | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
| Timeout (outbound CALL) | Socket's `OcppJMessageQueue.Sweep` clears the outbound lane at `CallTimeout` and returns synthetic CALLERROR `GenericError` / `"Timed out"` → `ChargerSocket` applies `ToCore` → Core `HandleFrameAsync` → `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Timed out"})`, or `"GenericError"` when the command sets `HidesErrorText` | `Completed = true`, `Error = true` |
| Disconnect | `ChargerSocket.EndAsync` applies `queue.Close()` returning synthetic CALLERROR `GenericError` / `"Error contacting charging station"` → Core `HandleFrameAsync` → `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})`, or `"GenericError"` when the command sets `HidesErrorText` | `Completed = true`, `Error = true` |
| Reply (success) | `HandleOutboundReplyAsync`, from `HandleResponse`'s outcome | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=false, ErrorMessage=<status info or null>})` | `Completed = true`, `Error = false` |
| Reply (failed / partial) | `HandleOutboundReplyAsync`, from `HandleResponse`'s outcome | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage=<status info or failed-item lines>})` | `Completed = true`, `Error = true` |
| Reply (deserialize fail) | `HandleOutboundReplyAsync`, from `ExecutionOutcome.Unreadable` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Incoming charger response could not be serialized."})` | `Completed = true`, `Error = true` |
| Reply (no command registered) | `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Action <action> is not implemented on our end."})` | `Completed = true`, `Error = true` |
| Reply (command throws) | `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error while handling charger response."})` | `Completed = true`, `Error = true` |
| OCPP error | `HandleOutboundReplyAsync`: command lookup, `HandleError` when a command is registered, then result | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage=error.ErrorDescription})`; uses `error.ErrorCode` instead when `HidesErrorText` is true | `Completed = true`, `Error = true` |

An inbound CALL whose lane times out is cleared by `Sweep` without a synthetic CALLERROR to Core; the next queued inbound CALL goes to Core. Inbound calls have no audit row.

Rules for the `ExecutionOutcome` a command returns (`Failed` becomes `Error`, `Info` becomes `ErrorMessage`):

- `Error = false` only when every status is accepted: `Accepted` for `GetBaseReport`, `RequestStartTransaction`, `RequestStopTransaction`, `Reset` (2.0.1), `GetVariables` (every result), and the 1.6 commands `RemoteStartTransaction`, `RemoteStopTransaction`, `Reset` and `ClearCache`; `Accepted`/`RebootRequired` for `SetVariables` and 1.6 `ChangeConfiguration`; `Accepted`/`Scheduled` for 1.6 `ChangeAvailability`; `Unlocked` for 1.6 `UnlockConnector`. 1.6 `GetConfiguration` has no status and returns success with `Info = null` once the reply is stored; deserialization failure returns `ExecutionOutcome.Unreadable`. Any other status sets `Error = true` and contributes to `ErrorMessage`: one `[Component.Instance.Variable: Status]` line each for `SetVariables` and `GetVariables`, or the status text (`Status (ReasonCode: AdditionalInfo)` when `StatusInfo` is present) for the 2.0.1 single-status commands, and the status text for the 1.6 commands. On success the single-status commands still store that status text as `ErrorMessage`; `SetVariables`, `GetVariables` and `GetConfiguration` store `null`. Unknown statuses are real problems from a CSMS perspective — asking the charger for something it does not know about is a configuration / support issue worth surfacing.
- A CALLERROR always sets `Error = true`. `ErrorMessage` is the OCPP error description, except when the command sets `HidesErrorText` (`ChangeConfigurationCommand` does), in which case only `ErrorCode` is stored. `HandleOutboundReplyAsync` looks up the command and calls `HandleError` when one is registered; exceptions are logged and the audit result is still written. `ChangeConfigurationCommand.HandleError` removes any pending configuration change.

## OCPP 1.6

OCPP 1.6 uses the same WebSocket endpoint, subprotocol negotiation, `ChargerSocket`, per-socket queue and `medinilla.core.request` envelope as 2.0.1. `ChargerSession.Protocol` is `ocpp1.6`; `CoreMessageDispatcher` selects `OcppCommsHandler`, which selects the keyed `IOcppCallRouter` for `Payload.Protocol`. Replies use the same route table lookup and fallback. The 1.6 profile sets `ReplyToUnknownMessageType = false`, so unsupported message types are ignored; invalid CALLs get `FormationViolation` instead of `FormatViolation`.

Charger-initiated actions registered for `ocpp1.6`: `BootNotification`, `Heartbeat`, `StatusNotification`, `DataTransfer`, `Authorize`, `StartTransaction`, `MeterValues`, `StopTransaction`. `Authorize` returns `IdTagInfo`; `Heartbeat` returns the current time; `StatusNotification` updates connector status (or station status when `connectorId` is 0) and emits the connector-status webhook; `DataTransfer` always returns `UnknownVendorId`. `BootNotification` updates station vendor, model and registration status, emits the bootup webhook, and is accepted for an unknown charger only when auto-registration is configured.

CSMS-initiated paths:

| gRPC path | Flow | OCPP 1.6 action |
| --- | --- | --- |
| `Ocpp16Service.GetConfiguration`, `ChangeConfiguration`, `UnlockConnector`, `ChangeAvailability`, `ClearCache`, `RotateAuthorizationKey` | `IOcpp16ConfigurationOperations` → keyed `ocpp1.6` `IOcppCallRouter.SubmitCallAsync` | Same name; `RotateAuthorizationKey` sends `ChangeConfiguration` for `AuthorizationKey` |
| `OcppService.RequestStartTransaction`, `RequestStopTransaction`, `Reset` | `IChargerCommandService` → keyed 1.6 `IChargerOperations` → keyed `ocpp1.6` `IOcppCallRouter.SubmitCallAsync` | `RemoteStartTransaction`, `RemoteStopTransaction`, `Reset` |
| `OcppService.SetVariables`, `GetVariables`, `GetBaseReport` | fixed `ocpp2.0.1` router | Refused for an `ocpp1.6` route: failed audit row and `OcppProtocolNotSupportedException` |
| `Ocpp16Service.ListStoredConfiguration` | `IOcpp16ConfigurationStore`, database only | No charger call |

Request validation and reset-type mapping are in [CSMS Service → gRPC mapping](./csms-service.md#grpc-mapping).

### 1.6 transactions

```
charger ──[2,id,"StartTransaction",{connectorId,idTag,meterStart,timestamp}]──► StartTransactionAction
  TransactionService.StartTransaction
    StartKey = connectorId | normalized idTag | timestamp | meterStart
    existing StartKey -> return the stored transaction number and authorization status
    otherwise authorize idTag; mark older open transactions on the connector SupersededByNewStart
    record Transaction (ocpp1.6, WireId null, Number returned as transactionId)
    emit transaction.started after recording, once per created transaction
charger ◄─[3,id,{transactionId,idTagInfo}]──────────────────────────────────────┘
```

`MeterValues` stores samples. A positive `transactionId` links a known 1.6 transaction (including one already stopped); absent, zero, unknown or negative IDs (including `-1`) store unlinked samples.

`StopTransaction` identifies the transaction by a known positive `transactionId`. A `-1` stop ends the only open transaction on that charger with the same `idTag` that started no later than the stop and is not `SupersededByNewStart`. A known open transaction whose stop is not dated before `StartedAt` is ended with stop reason and meter stop; `EnergyWh` is stop minus start unless the meter reading went backwards (then it stays null and the transaction is flagged `MeterWentBackwards`), and `SupersededByNewStart` is cleared. A later stop, also not dated before `StartedAt`, with a different time or meter stop keeps the first end and flags a conflict. When no known transaction matches (unknown ID, unmatched `-1`, or stop dated before `StartedAt`), an identical retry of a stored `StopKey` changes nothing; otherwise the stop is stored for review with `StopWithoutId` for `-1` and `UnknownTransactionId` otherwise. The reply carries `IdTagInfo` only when the request has a non-whitespace `idTag`. Retry and review-reason rules are in [CSMS Service → Registration, tokens and transactions](./csms-service.md#registration-tokens-and-transactions).

## Stored configuration

`Ocpp16ConfigurationStore` keeps OCPP 1.6 configuration keys per charger in `StoredConfigurationKey`. `AuthorizationKey` is never stored or returned.

### GetConfiguration

```
gRPC Ocpp16Grpc.GetConfiguration
  -> IOcpp16ConfigurationOperations.GetConfigurationAsync
  -> keyed ocpp1.6 router SubmitCallAsync -> GetConfiguration CALL
charger reply -> GetConfigurationCommand.HandleResponse
  -> Ocpp16ConfigurationStore.ApplyGetConfigurationReplyAsync
       reported keys: upsert by trimmed upper-case key
         invalid keys (blank, AuthorizationKey, key > 50 chars, value > 500 chars) ignored
         inserted rows: ReadOnly from reply, RebootRequired = false, UpdatedAt = current time
         existing rows: update Key, Value, ReadOnly, UpdatedAt
       UnknownKey entries: remove the stored row unless the same key was also reported
  -> ExecutionOutcome(false, null)
```

Only the reply's `UnknownKey` list removes stored rows; a requested key missing from both `ConfigurationKey` and `UnknownKey` stays stored. A deserialization failure returns `ExecutionOutcome.Unreadable` without changing stored rows; a CALLERROR uses the default no-op `HandleError` and leaves stored rows unchanged.

### ChangeConfiguration

```
gRPC Ocpp16Grpc.ChangeConfiguration
  -> validate key (non-blank, max 50) and value (max 500); reject AuthorizationKey
  -> Ocpp16ConfigurationStore.StorePendingChangeAsync(messageId, key, value)
  -> keyed ocpp1.6 router SubmitCallAsync
       submit failure -> RemovePendingChangeAsync and rethrow
charger reply -> ChangeConfigurationCommand.HandleResponse
  -> Ocpp16ConfigurationStore.ApplyChangeConfigurationReplyAsync(messageId, status)
       pending row found:
         Accepted/RebootRequired -> upsert stored key with Value, UpdatedAt and
           RebootRequired = (status == RebootRequired); inserted row has ReadOnly = false,
           existing row keeps Key and ReadOnly
         any other status -> remove pending row without storing
       pending row always removed when found
  -> ExecutionOutcome(failed, status.ToString())
```

`StorePendingChangeAsync` prunes pending changes older than one day across all chargers. When no pending configuration change matches the reply message id, `ChangeConfigurationCommand` passes `Accepted`, `Rejected` or `NotSupported` replies to the credential rotation service (see [Key rotation](#key-rotation)). A deserialization failure or CALLERROR calls `ApplyChangeConfigurationReplyAsync` with `Unknown`, which removes any pending change.

### ListStoredConfiguration

`Ocpp16Grpc.ListStoredConfiguration` delegates to `IOcpp16ConfigurationOperations.ListStoredConfigurationAsync` and `IOcpp16ConfigurationStore.ListStoredConfigurationAsync`. It reads PostgreSQL only (no route or charger call), excludes `AuthorizationKey`, orders by the normalized key and returns `Key`, `Value`, `ReadOnly`, `RebootRequired` and `UpdatedAt`. An unknown charger returns an empty list without error.

### BootNotification

After an accepted 1.6 `BootNotification`, `BootNotificationAction` clears `RebootRequired` on the charger's stored keys with `ClearRebootRequiredAsync`. A failure is logged and does not reject the boot.

OCPP 2.0.1 configuration reports use `GetBaseReport` and `NotifyReport` instead: `NotifyReportAction` → `ChargerConfigService.IngestReport` enforces increasing `SeqNo` per `RequestId`, requires no earlier sequence number to be missing on every report, stores component/variable rows, and when `Tbc` is false clears that request's sequence tracking and emits `charger.registration.completed` after saving. Invalid or missing sequence numbers return `OccurrenceConstraintViolation`.

## Key rotation

OCPP 1.6 `AuthorizationKey` rotation uses `Ocpp16Service.RotateAuthorizationKey` and a pending key on the charger credential row. Credential hashing, cache propagation and disconnect details are in [Charger Authentication → Key rotation (OCPP 1.6)](./charger-authentication.md#key-rotation-ocpp-16).

1. `Ocpp16Grpc.RotateAuthorizationKey(client_identifier, replace_pending)` → `IOcpp16ConfigurationOperations.RotateAuthorizationKeyAsync`. It generates 20 random bytes (lower-case hex) as the `ChangeConfiguration` value for key `AuthorizationKey`.
2. `OcppCallRouter.EnsureReachableAsync` checks the route and protocol before changing credentials. A missing route throws `ChargerNotConnectedException`. A route with another protocol records a failed `ChangeConfiguration` audit row and throws `OcppProtocolNotSupportedException`.
3. `IChargerCredentialRotationService.StartRotationAsync` rejects a revoked credential, or an existing pending rotation when `replace_pending` is false, with `ProvisioningConflictException`. It stores the replacement key hash as pending with `PendingMessageId = messageId`, increments `Version`, leaves the effective key unchanged, and calls `IChargerCredentialNotifier.ChangedAsync(..., disconnect: false)`.
4. `OcppCallRouter.SubmitCallAsync` sends the `ChangeConfiguration` CALL. A `ChargerNotConnectedException` or `OcppProtocolNotSupportedException` from submit cancels the pending rotation. A routing-table add or transport send failure leaves the pending rotation in place.
5. `BasicChargerAuthenticator` accepts the pending key while one is stored and reports the pending-key login with the pending key version. The monolith calls `PromotePendingKeyAsync` directly; the gateway publishes `KeyLoginReport` on `medinilla.core.request` and Core's `KeyLoginReportHandler` (selected by `CoreMessageDispatcher`) calls `PromotePendingKeyAsync`. Promotion moves the pending hash to effective, sets `KeyVersion = PendingKeyVersion`, increments `Version`, clears pending, and notifies the credential cache with disconnect.
6. `ChargerSocket` recheck accepts an authenticated version equal to either the effective or pending key version; another effective/pending version closes the socket with `Credential changed`.
7. `ChangeConfigurationCommand.HandleResponse` handles the reply:
   - `Accepted`: `AcceptRotationAsync` promotes the pending key when no pending configuration change matched the message id.
   - `Rejected` or `NotSupported`: `RejectRotationAsync` clears pending and increments `Version`; the effective key stays.
   - `RebootRequired`, an unreadable reply or any other status: the pending key stays until a pending-key login promotes it.
   - `CALLERROR`: `HandleError` removes any pending configuration change but leaves the pending rotation in place; the audit row stores `ErrorCode` because `ChangeConfigurationCommand` hides error text.
8. On promotion, the credential-change broadcast closes sockets with no credential version or a version lower than the effective key version (`IChargerConnections.CloseAsync` with `keepCredentialKeyVersion`); sockets authenticated with the pending key remain open. `SetChargerPassword` and `RevokeChargerCredential` clear any pending rotation.

## Concurrent requests in one direction

| # | Event | Result |
| --- | --- | --- |
| 1 | Charger sends inbound `req-1` | Socket's queue takes the inbound lane via `FromCharger` and returns the CALL in `ToCore`; socket forwards it to Core and the action runs |
| 2 | Charger sends inbound `req-2` while `req-1` is in flight | Queue buffers it in the per-socket inbound FIFO; if the queue is full it returns `CALLERROR` (`GenericError`, `"Inbound queue full."`) in `ToCharger` for the socket to write and drops the frame |
| 3 | Core replies to `req-1` | Socket feeds the reply to `FromCore`; queue clears the inbound lane, returns the reply in `ToCharger`, and hands the lane to `req-2` returning it in `ToCore` in the same locked step |
| 4 | Core handles `req-2` | Action runs after `req-1` |
| 5 | CSMS submits outbound `out-1` | `SubmitCallAsync` registers audit and routing entry and sends through the transport (Redis delivery list or in-process `IChargerConnections`); the socket's `FromCore` takes the outbound lane and returns `out-1` in `ToCharger` |
| 6 | CSMS submits outbound `out-2` while `out-1` is in flight | Delivered to the socket; `FromCore` sees the outbound lane busy, so it is queued in the per-socket outbound FIFO (no length limit) |
| 7 | Charger replies to `out-1` | Socket feeds the reply to `FromCharger`; queue clears the outbound lane, returns the reply in `ToCore` and hands the lane to `out-2` returning it in `ToCharger` for the socket to write |
| 8 | Core handles the reply to `out-1` | Routing-table lookup, command response handling (`HandleResponse` or `HandleError`), audit result |

Inbound and outbound lanes are independent, so a charger request and a CSMS request can be in flight at the same time. Each socket's queue owns both lanes in gateway memory in `Medinilla.Sequencing`; the same rules apply in WebApi and Monolith. Core has no lanes and no queues for calls. Unmatched replies in either direction are logged and dropped by the queue. A lane whose call has been in flight for `CallTimeout` (default 90 seconds) expires at `CallTimeout`: an outbound CALL yields a synthetic `CALLERROR` (`GenericError`, `"Timed out"`) in `ToCore` and the next queued outbound CALL goes to the charger; an inbound CALL is dropped without an error and the next queued inbound CALL goes to Core. The socket's sweep timer calls `queue.Sweep()` every `SweepInterval` (default 5 seconds); defaults and options are in [Configuration → Call sequencing options](./configuration.md#call-sequencing-options). See [Sequencing](./sequencing.md#timeouts).

## Disconnect

| # | Component | Action |
| --- | --- | --- |
| 1 | `ChargerSocket` | Receive loop exits on close status, closed or aborted socket, or cancellation |
| 2 | `ChargerSocket.EndAsync` | `ConnectionRegistry.Remove(chargerId, connectionId)` removes only if this connection still owns the entry |
| 3 | `ChargerSocket.EndAsync` | Applies `queue.Close()` before sending the disconnect to Core. `Close` returns synthetic CALLERROR `GenericError` / `"Error contacting charging station"` in `ToCore` for the in-flight and every queued outbound CALL and drops inbound CALLs. The socket forwards `ToCore` through the ingress; `RedisChargerIngress` publishes them to the work queue, `InProcessChargerIngress` calls the router directly |
| 4 | `ChargerSocket.EndAsync` | Calls `IChargerIngress.DisconnectAsync(session)`. `RedisChargerIngress` untracks the route in `GatewayRouteKeeper`, calls `IChargerRouteTable.UnregisterAsync` (best effort; non-cancellation failures are logged), and publishes `ClientDisconnect`. `InProcessChargerIngress` unregisters the route and calls the router directly |
| 5 | Core `OcppCallRouter.HandleDisconnectAsync` | Does nothing. The charger keeps its `RegistrationStatus`, so it can reconnect without another `BootNotification` |
| 6 | Core `OcppCallRouter.HandleFrameAsync` for each synthetic CALLERROR | Routes the reply through the normal reply path: routing-table lookup and removal, `HandleError` when the command is registered, audit row closed with `Error = true` and the error description (`"Error contacting charging station"` or `"Timed out"`; the error code `GenericError` when the command sets `HidesErrorText`). Replies never write the route table |
| 7 | `ChargerSocket.DisposeAsync` | Cancels the token, stops the sweep and recheck loops, awaits `EndAsync`, closes the socket with `NormalClosure` / `Service disposing` (5-second close timeout, then abort), and disposes the socket, send lock and token source |

Queued inbound CALLs are dropped by the socket's queue and receive no error. They are discarded with the socket.

If the process dies without disposing, the charger's route key `medinilla.ocpp.route.{chargerId}` expires after 90 seconds (`OcppSequencing.RouteTtl`) because `GatewayRouteKeeper` stops refreshing it, and `routing:out:{messageId}` entries expire after 1 hour (`OcppSequencing.RoutingEntryTtl`). Per-socket queue state is in memory and dies with the gateway process.
