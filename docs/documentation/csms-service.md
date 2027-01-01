---
title: CSMS Service
description: Work queue consumer, stateless router and command dispatch paths.
sidebar_position: 9
---

# CSMS Service

Project: `Medinilla.Core.Service` (host); kernel `Medinilla.Core` and modules `Medinilla.Core.Ocpp201` and `Medinilla.Core.Ocpp16`. See
[Architecture → Kernel and modules](./architecture.md#kernel-and-modules) for the project structure and keyed
protocol registration.

## Worker

`src/Core/Medinilla.Transport.Redis/Core/RedisWorkQueueWorker.cs`

```csharp
internal sealed class RedisWorkQueueWorker(
    IReceiver receiver,
    RedisTransportOptions options,
    CoreMessageDispatcher dispatcher,
    ILogger<RedisWorkQueueWorker> logger) : BackgroundService
```

`ExecuteAsync` takes one of 100 slots (`GateLimit`) before each receive, calls `receiver.ReceiveAsync(options.WorkQueue, stoppingToken)` (default `medinilla.core.request`), logs the length of each non-null envelope, parses it as `QueuedMessageRequest`, and dispatches it with `_ = Task.Run(() => dispatcher.DispatchAsync(request))`. A null receive releases its slot and continues; receive errors and malformed envelopes are logged separately and release their slot. Cancellation ends the loop. On shutdown the worker waits for running handlers by reacquiring all 100 slots. The core host opts in with `AddRedisWorkQueueWorker()`.

## Work queue consumer

`src/Core/Medinilla.Transport.Redis/Core/CoreMessageDispatcher.cs` — `public sealed class CoreMessageDispatcher`

`DispatchAsync(QueuedMessageRequest request)` creates a DI scope, and resolves only the selected scoped handler with `GetRequiredService`: `CredentialRequest` goes to `RedisCredentialRequestHandler`; `KeyLoginReport` goes to `KeyLoginReportHandler`; everything else goes to `OcppCommsHandler`. Exceptions are caught and logged with the charger id.

`src/Core/Medinilla.Transport.Redis/Core/KeyLoginReportHandler.cs` — `KeyLoginReportHandler.HandleAsync` calls `IChargerCredentialRotationService.PromotePendingKeyAsync(clientIdentifier, KeyVersion)` and returns without a reply. A missing rotation service fails resolution and is logged as an error by the dispatcher.

`src/Core/Medinilla.Transport.Redis/Core/OcppCommsHandler.cs` — `OcppCommsHandler.HandleAsync` checks the `Comms` payload and protocol, resolves the keyed `IOcppCallRouter` for `Comms.Protocol`, and handles the message type. An envelope without `Payload`, with an empty protocol, or with no registered router is logged at error level and dropped; there is no default protocol.

| Message | Handler |
| --- | --- |
| `CredentialRequest` | `RedisCredentialRequestHandler.HandleAsync`: reads the credential through `IChargerCredentialSource` (PostgreSQL), fills the Redis cache on `Found`, and replies with `CredentialReply` on the request routing key. Unknown chargers are not cached. See [Charger Authentication](./charger-authentication.md#credential-lookup-and-the-redis-cache) |
| `KeyLoginReport` | `KeyLoginReportHandler.HandleAsync`: calls `IChargerCredentialRotationService.PromotePendingKeyAsync(clientIdentifier, KeyVersion)`; no reply. Split gateways send this after a charger logs in with a pending rotated key |
| `CommsMessageType.OcppFrame` | `OcppCommsHandler`: router call `HandleFrameAsync(new IngressFrame(request.ClientIdentifier, comms.ConnectionIdentifier, request.RoutingKey, comms.Payload.ToByteArray()))` |
| `CommsMessageType.ClientDisconnect` | `OcppCommsHandler`: `HandleDisconnectAsync(request.ClientIdentifier, comms.ConnectionIdentifier)` |
| Anything else | `OcppCommsHandler`: logged and dropped |

## Call router

`src/Core/Medinilla.Core.Abstractions/IOcppCallRouter.cs` and `src/Core/Medinilla.Core/Routing/OcppCallRouter.cs`

`OcppCallRouter` lives in the kernel namespace `Medinilla.Core.Routing` and implements `IOcppCallRouter`. `AddOcpp201()` registers the 2.0.1 `OcppProtocolProfile` through `AddOcppProtocol` for `OcppProtocols.Ocpp201` (`"ocpp2.0.1"`), and `AddOcpp16()` registers the 1.6 profile for `OcppProtocols.Ocpp16` (`"ocpp1.6"`). `AddOcppProtocol` registers the profile, `OcppCallRouter`, `IOcppActionsFactory` and `IOcppChargerCommandFactory` keyed by the protocol name; each module registers its own actions and commands under the same key. The interface lives in `Medinilla.Core.Abstractions`. The router is stateless about sequencing: it keeps no lanes and no queues. Transports, the dispatcher and gRPC call it directly.

| Method | Behaviour |
| --- | --- |
| `HandleFrameAsync(frame)` | Parses the OCPP frame. CALL: validates, executes the action and sends the reply via the route table (falling back to the frame's routing key and connection id, with the router's own protocol, when there is no route). CALLRESULT/CALLERROR: routes the outbound reply. Other message types get a `MessageTypeNotSupported` CALLERROR when `OcppProtocolProfile.ReplyToUnknownMessageType` is true and are ignored otherwise. An invalid CALL with a readable message id gets the profile's format error CALLERROR (`FormatViolation` for 2.0.1, `FormationViolation` for 1.6); without one it is logged and dropped. Invalid replies are logged and dropped. |
| `HandleDisconnectAsync(chargerId, connectionId)` | Does nothing. A disconnect leaves `RegistrationStatus` unchanged, so a charger can reconnect without a new `BootNotification`. |
| `EnsureReachableAsync(chargerId, request)` | Runs the same route lookup and protocol check as `SubmitCallAsync` and sends nothing. A missing route throws `ChargerNotConnectedException`; a route whose protocol differs from the router profile registers a failed audit row, names both protocols in `OcppProtocolNotSupportedException` and throws. On success it does not open an audit row. |
| `SubmitCallAsync(chargerId, request)` | Reads the route (`ChargerNotConnectedException` when absent). If the route protocol differs from the router profile, records the command as failed with an error naming both protocols and throws `OcppProtocolNotSupportedException` without sending. Otherwise registers the audit row, adds the routing-table entry and sends the CALL directly through `IChargerTransport`. |

The router only reads the route table (`IChargerRouteTable.GetAsync`). `ChargerService` reads it to fill `connected` and `protocol`, with one `GetManyAsync` call per page. Replies (CALLRESULT/CALLERROR), including the synthetic CALLERRORs produced by the socket's queue, never write the route table.

### Charger route table

`IChargerRouteTable` (`src/Core/Medinilla.Core.Abstractions/Sequencing/IChargerRouteTable.cs`) has `GetAsync`, `GetManyAsync`, `RegisterAsync`, `RefreshAsync` and `UnregisterAsync`, using `ChargerRoute(RoutingKey, ConnectionId, Protocol)`.

- `RedisChargerRouteTable` (`src/Core/Medinilla.Transport.Redis/Core/RedisChargerRouteTable.cs`) stores `medinilla.ocpp.route.{chargerId}` as `routingKey|connectionId|protocol` with a 90-second TTL (`OcppSequencing.RouteTtl`). A value that does not split at the last two `|` into three non-empty parts counts as no route. `RegisterAsync` sets the value unconditionally. `RefreshAsync` extends the TTL only if the stored value is still equal to the route (including the protocol); if that condition fails, it re-creates the key only when it is missing. `UnregisterAsync` deletes the key only when the stored value matches the route (including the protocol). The gateway owns writes: `RedisChargerIngress` registers on connect and unregisters on disconnect, and `GatewayRouteKeeper` refreshes tracked routes every 30 seconds (`OcppSequencing.RouteRefreshInterval`). Core only calls `GetAsync` and `GetManyAsync`.
- `InMemoryChargerRouteTable` (`src/Core/Medinilla.Transport.InProcess/Sequencing/InMemoryChargerRouteTable.cs`) keeps the same rules in memory: unconditional register, refresh only re-creates a missing key (never overwrites a newer route), and unregister only removes a matching route. `InProcessChargerIngress` registers the route on connect and unregisters it on disconnect before calling the router. There is no keeper or expiry.

### Inbound call path

An inbound CALL arrives through `HandleFrameAsync`. The router parses the CALL, resolves the action for the profile, checks the charger's registration status and runs it, then sends the encoded `Result` or `Error` through `IChargerTransport`, using the route table's current route or the frame's routing key and connection id when there is no route. An unknown action returns `NotImplemented`; a charger whose `RegistrationStatus` is not `Accepted` gets `SecurityError` (except for `BootNotification`); an invalid payload gets the profile's format error with `"Invalid OCPP payload."`; an action that throws returns `InternalError`. A reply send failure is logged. The reply is sent directly and never goes through the work queue.

Per-socket ordering at the gateway keeps one inbound CALL in flight per socket. Core itself has no lane checks and no special handling for re-sent CALLs. The socket's queue buffers extra inbound CALLs in memory and returns a `CALLERROR` (`GenericError`, `"Inbound queue full."`) for the socket to write when its queue limit is reached.

### Outbound call path

`SubmitCallAsync` looks up `IChargerRouteTable.GetAsync(chargerId)`; a missing route throws `ChargerNotConnectedException`. A route with a protocol other than the router profile is recorded as failed and throws `OcppProtocolNotSupportedException` without sending. Otherwise it calls `ICommandExecutionService.RegisterExecution(chargerId, messageId, action)`, adds `messageId → action` to the routing table (`OcppSequencing.RoutingEntryTtl`, 1 hour) and sends the payload to the route's connection through `IChargerTransport.SendAsync`. All of this happens in the caller's request path; there is no outbound work-queue envelope.

If adding the routing entry or sending throws, the router logs it, calls `SetExecutionResult` with `Error = true` and `ErrorMessage = "Error contacting charging station"`, removes the routing entry and rethrows.

Per-socket outbound ordering at the gateway sends one CALL at a time to each socket. Extra outbound CALLs are queued in the socket's queue in gateway memory without a length limit.

### Outbound response path

A charger CALLRESULT or CALLERROR is an outbound response. `HandleFrameAsync` does not read the route table; it calls `HandleOutboundReplyAsync` directly.

`HandleOutboundReplyAsync` looks up the action in the routing table. If the entry is missing it logs an error and returns. Otherwise it removes the entry, then:

- CALLRESULT: resolves the command with `IOcppChargerCommandFactory`, runs `HandleResponse`, and writes the audit result from its `ExecutionOutcome`. Missing commands, throwing commands and unreadable payloads close the audit row with an error.
- CALLERROR: resolves the command, logs the error and calls its `HandleError` when there is one (exceptions are logged), then writes the audit result with `Error = true`. The audit message is the OCPP error description, or only the error code when the command sets `HidesErrorText` (OCPP 1.6 `ChangeConfiguration`); for that command the log also contains only the code.

The socket's queue drops replies that do not match the in-flight id before they reach Core. Synthetic CALLERRORs for timeouts and disconnects carry the original message id, reach Core through the normal inbound path, go through the same `HandleError` call when the command overrides it, and close the audit row with `"Timed out"` or `"Error contacting charging station"`. For OCPP 1.6 `ChangeConfiguration`, which hides error text, these timeout and disconnect CALLERRORs, like every other CALLERROR for that command, record only `GenericError`.

### Timeouts and disconnect at the edge

`Medinilla.Sequencing` owns lane state in each socket's `OcppJMessageQueue` in the gateway process. `ChargerSocket` runs a `PeriodicTimer` for `Ocpp:Sequencing:SweepInterval` (when positive) and applies `queue.Sweep()` on each tick; `Sweep` clears a lane once its call has been in flight for `CallTimeout`:

- Inbound timeout: clears the inbound lane and returns the next queued inbound CALL to Core (no synthetic error for the timed-out inbound CALL).
- Outbound timeout: clears the outbound lane, returns a synthetic CALLERROR `GenericError` / `"Timed out"` to Core for the timed-out id, and returns the next queued outbound CALL for the socket to write.
- Disconnect: `ChargerSocket.EndAsync` applies `queue.Close()` before sending the disconnect to Core; `Close` returns a synthetic CALLERROR `GenericError` / `"Error contacting charging station"` to Core for the in-flight and queued outbound CALLs and drops the in-flight and queued inbound CALLs.

Core never sweeps lanes. See [Sequencing](./sequencing.md).

### Reply addressing

Replies and outbound calls use the route table's current route for the charger. Only when the table has no entry do replies to inbound CALLs fall back to the frame's routing key and connection id. Outbound calls have no frame, so with no route they fail with `ChargerNotConnectedException` on submit. A reply to a queued CALL from a connection that has since been replaced goes to the new connection; that consequence is accepted.

## Exception

`src/Core/Medinilla.Core/Exceptions/ChargerNotConnectedException.cs`

```csharp
public sealed class ChargerNotConnectedException(string clientIdentifier)
    : Exception($"Charger '{clientIdentifier}' is not connected to any instance.")
{
    public string ClientIdentifier { get; } = clientIdentifier;
}
```

## Command execution audit

Outbound calls are audited through `ICommandExecutionService` (`src/Core/Medinilla.Core/Services/ICommandExecutionService.cs`):

```csharp
public interface ICommandExecutionService
{
    Task RegisterExecution(string clientIdentifier, string messageId, string actionName);
    Task SetExecutionResult(string clientIdentifier, ExecutionResult result);
    Task<IEnumerable<ExecutionResult>> FetchExecutionsForCharger(string clientIdentifier);
}
```

| Method | Caller | Effect |
| --- | --- | --- |
| `RegisterExecution` | `OcppCallRouter.SubmitCallAsync`; also `EnsureReachableAsync` on a protocol mismatch | Inserts a `CommandExecution` row (`Completed = false`, `Error = false`, `StartTime = UtcNow`) |
| `SetExecutionResult` | `OcppCallRouter` on a protocol mismatch, send/routing failure and on replies, including synthetic CALLERRORs for timeouts and disconnects | Updates the row by `MessageId` (`Completed = true`, `Error`, `ErrorMessage`, `EndTime = UtcNow`) |
| `FetchExecutionsForCharger` | `MedinillaGrpc.FetchExecutedCommands` | Reads back the rows for a charger |

The full state machine and per-handler rules live in [Message Flows → Command audit](./message-flows.md#command-audit).

Implementation pieces:

| File | Role |
| --- | --- |
| `src/Core/Medinilla.Core/Services/ExecutionResult.cs` | `public sealed record ExecutionResult(string MessageId, string ActionName, bool Error, string? ErrorMessage, bool Completed = false)` |
| `src/Core/Medinilla.Core/DataAccess/Relational/Models/Audit/CommandExecution.cs` | EF entity; mapped to table `core_command_executions` with an index on `MessageId` |
| `src/Core/Medinilla.Core/Services/CommandExecutionService.cs` | `ICommandExecutionService` implementation; reads and writes `CommandExecution` through `MedinillaOcppDbContext` |

## Registration, tokens and transactions

- `ChargingStation.RegistrationStatus` is `Pending`, `Accepted` or `Rejected`. `BootNotification` sets it to `Accepted` and is the only action allowed while the status is not `Accepted`. Other known actions get `SecurityError`; an unknown action returns `NotImplemented` before the status check.
- Tokens are matched on `IdToken.NormalizedToken` (trimmed, upper case), so case does not matter. Remote start tokens are 20 random base32 characters.
- Transactions are split by protocol; no table is shared. OCPP 1.6 uses `Ocpp16Transaction` (`core_ocpp16_transactions`); OCPP 2.0.1 uses `TransactionEvent` (`core_ocpp201_transaction_events`), `TransactionSnapshot` (`core_ocpp201_transaction_snapshots`) and `TransactionSample` (`core_ocpp201_transaction_samples`). The public ID in webhooks is the charger's own transaction ID for 2.0.1 and `Number` as text for 1.6.
- `Ocpp16Transaction` has a positive, database-generated `Number`, unique within the table, returned on `StartTransaction`. It keeps the presented token and optional matched token even when authorization fails, the stored `AuthorizationStatus`, nullable `StartedAt`/`MeterStartWh` and `EndedAt`/`MeterStopWh`, `EnergyWh` (stop minus start, null when the meter went backwards), `StopReason`/`RawStopReason`, `StopToken`, the `StartKey`/`StopKey` retry keys, `ReviewReason` and a `Version` concurrency token. Its sample table links to the transaction optionally, so readings outside a transaction are still stored.
- `Ocpp16TransactionSample` (`core_ocpp16_transaction_samples`) deduplicates by station, optional transaction, optional connector, timestamp, measurand, location, context and phase; a repeated reading is skipped, a differing value keeps the first and logs a warning. Units are normalised to base units (`kWh` to `Wh`, `kW` to `W`, `kvarh` to `varh`, and so on).
- 2.0.1 `TransactionEvent` rows stay in the 2.0.1 module, are deduplicated by station, transaction ID and sequence number, and store every non-replayed event whatever the authorization result. A missing or blank transaction ID gets an `OccurrenceConstraintViolation` error and nothing is saved; the table also has a `CHECK ("TransactionId" ~ '\S')` constraint. Events link only to a matched known `IdToken` and keep the `AuthorizationStatus`; raw presented and stop tokens are not stored.
- 2.0.1 `TransactionSnapshot` keeps one row per station and transaction ID, created by the first event: `Consumption` (empty until `Ended` arrives; unphased outlet `EnergyActiveImportRegister` from the last `TransactionBegin` to the last `TransactionEnd` or `SamplePeriodic` reading, using the end value when it is lower), `StartedAt` from `Started` (empty until it arrives), `EndedAt` from `Ended` (empty while the transaction is open), and a `Version` concurrency token that every event changes, so parallel messages for one transaction conflict and retry. A late event recalculates `Consumption`; a second `Ended` updates the row without a second webhook.
- 2.0.1 `TransactionSample` rows link to their event and store the station, charger transaction ID, timestamp, measurand, location, context, phase, unit and value. Units are normalised the same way. Readings repeated in another event are stored again.
- OCPP 1.6 `StartTransaction` always stores the transaction and returns an integer ID and the real authorization status. A retry with the same connector, normalised `idTag`, timestamp and `meterStart` returns the original ID and stored status without another check or webhook. An older open transaction on the same connector that started no later than the new start is marked `SupersededByNewStart`.
- OCPP 1.6 `MeterValues` links a known positive ID (also after stop); absent, zero, unknown or negative IDs (including `-1`) store samples without a transaction.
- OCPP 1.6 `StopTransaction` ends a known open transaction whose stop is not dated before `StartedAt`, sets `EnergyWh` to `meterStop` minus `meterStart` unless the meter went backwards (then `EnergyWh` stays null and the transaction is flagged `MeterWentBackwards`), sets the stop reason (default `Local`), and clears `SupersededByNewStart`. A stop dated before `StartedAt` never matches, even when the transaction has already ended. Any other later stop for a known transaction with the same time and `meterStop` changes nothing; a different time or `meterStop` sets `ConflictingStop` without a second webhook. A `-1` stop ends the only open transaction on that charger with the same `idTag` that started no later than the stop and is not `SupersededByNewStart`, and saves its `StopKey` there so a resend changes nothing. A stop that does not match a transaction is stored for review with `StopKey` set and reason `StopWithoutId` for `-1` or `UnknownTransactionId` otherwise; an identical retry matches the stored `StopKey` and changes nothing. Transactions stopped by their own ID do not get a `StopKey`.
- Unique indexes on `Number`, `(ChargingStationId, StartKey)`, `(ChargingStationId, StopKey)` and the 1.6 sample natural key protect retries and parallel replicas on 1.6; 2.0.1 has unique indexes on `(ChargingStationId, TransactionId, SeqNo)` for events and `(ChargingStationId, TransactionId)` for snapshots. `ConflictRetry` clears the change tracker and reruns the work up to five attempts after a unique violation or concurrency conflict.

### Review reasons

`ReviewReason` on `Ocpp16Transaction` is set when a record is incomplete or conflicting; OCPP 2.0.1 never sets a review reason.

| Review reason | Meaning |
| --- | --- |
| `ConflictingStop` | A later stop for the same transaction, not dated before `StartedAt`, differs in time or `meterStop`; the first end is kept. |
| `MeterWentBackwards` | `meterStop` is below `meterStart`; `EnergyWh` stays null. |
| `StopWithoutId` | A `-1` stop had no `idTag`, or not exactly one open transaction matched it; stored unmatched for review. |
| `SupersededByNewStart` | A new start on the same connector with a start time not earlier than this open transaction's start arrived. |
| `UnknownTransactionId` | A stop other than `-1` did not match a known transaction (unknown ID, or stop dated before `StartedAt`); stored unmatched. |

### Transaction webhooks

`transaction.started` and `transaction.ended` are emitted after the commit, from a `TransactionLifecycleSnapshot`. Normally each transaction emits one started and one ended event; a 2.0.1 `Started` event with a new sequence number emits `transaction.started` again, while a retried 1.6 start or stop, a 2.0.1 duplicate sequence number, a second 2.0.1 `Ended`, a conflicting stop and a repeated 1.6 sample emit no additional lifecycle event. `TransactionLifecycleEvent` carries `charger_id`, `account_id`, the public `transaction_id` (the charger's own ID for 2.0.1; `Number` as text for 1.6), `timestamp` (start time for started, end time for ended), optional `consumption_wh` when energy is known, and optional `review_reason` when a 1.6 transaction was flagged. Unauthorized 1.6 starts still emit `transaction.started` and are stored. Unmatched 1.6 stops emit `transaction.ended` with a review reason and no consumption.

## Query service

`src/Core/Medinilla.Adapters.Grpc/Services/MedinillaQueryGrpc.cs` exposes `GetCharger` and `ListChargers`; `AddGrpcAdapter()` registers the gRPC services (`MedinillaGrpc`, `Ocpp16Grpc`, `MedinillaQueryGrpc` and `ProvisioningGrpc`) and `MapGrpcAdapter()` maps them all.

`IChargerService` returns `ChargerReadModel` / `IReadOnlyList<ChargerReadModel>` from `Medinilla.Core/Services/`. `ChargerService` (`src/Core/Medinilla.Core/Services/ChargerService.cs`) materializes the connector list, including each connector's `ConnectorType`, so the read model carries no EF entity, navigation property, or deferred query. `ListPaged` orders by `client_identifier`, uses 50 when `limit` is zero or negative, caps positive values at 200 and clamps a negative `offset` to 0.

`src/Core/Medinilla.Adapters.Grpc/Mapping/query/ChargerMapping.cs` — `MedinillaMapping.MapCharger` is a pure read-model → protobuf mapper: it only converts in-memory values and formats timestamps.

A missing charger surfaces as `ChargerNotFoundException` (owned by `Medinilla.Core`), which `MedinillaQueryGrpc.GetCharger` translates to an `RpcException` with `StatusCode.NotFound`. Blank `client_identifier` remains `InvalidArgument`; `ListChargers` rejects a missing or invalid `account_id` with `InvalidArgument`.

The gRPC contracts carry the connector and station status fields:

- `Connector.evse_id` is `optional`; it is unset for a connector reported without an EVSE. `Connector.connector_type` is empty until an OCPP 2.0.1 `NotifyReport` reports the `ConnectorType` variable; OCPP 1.6 never sets it. `Connector` also carries optional `error_code`, `vendor_error_code`, `vendor_id` and `info`.
- `Charger` carries optional `status`, `error_code`, `vendor_error_code`, `vendor_id` and `info`, plus `status_updated_at` (unset until a station status is reported).
- `Charger.protocol` is the route's negotiated subprotocol (`ocpp2.0.1` or `ocpp1.6`); it is empty when the charger has no route. In the Redis route table a stale route remains until its TTL expires.
- `Charger.latest_boot_notification_reason` is empty when the charger booted without a reason. OCPP 1.6 never sets a boot reason, so it is always empty for 1.6 chargers.

## Connector status and boot webhook fields

`StatusNotificationEvent` carries `charger_id`, `account_id`, `connector_id`, `connector_status` and `timestamp`, and optional `evse_id`, `error_code`, `vendor_error_code`, `vendor_id` and `info`. A report with `connector_id = 0` (either protocol) or `evse_id = 0` (OCPP 2.0.1) is a station status report; its event has `connector_id = 0` and no `evse_id`. A connector reported without an EVSE (OCPP 1.6) also has no `evse_id`. OCPP 2.0.1 StatusNotification carries no fault fields. Fault fields are present only while the charger reports them; a later report clears them.

`BootupEvent.boot_reason` is optional. OCPP 1.6 has no boot reason field, so it is always omitted there. OCPP 2.0.1 sets it to the enum name, or `UnkownReason` when the value has no name.

## Provisioning gRPC

`src/Core/Medinilla.Adapters.Grpc/Services/ProvisioningGrpc.cs` exposes `ProvisioningService` with `CreateAccount`, `CreateCharger`, `SetChargerPassword` and `RevokeChargerCredential`. It delegates to the scoped `IChargerProvisioningService` (`ChargerProvisioningService`), maps duplicate identities to `AlreadyExists`, unknown account or charger to `NotFound`, concurrency conflicts to `Aborted`, argument errors to `InvalidArgument`, and returns `propagated = false` when the notifier fails after the commit. **The gRPC API itself has no authentication** and returns charger passwords, so it must stay on a private network. Input formats, status codes and propagation details are in [Charger Authentication](./charger-authentication.md#provisioning-over-grpc).

## gRPC mapping

`src/Core/Medinilla.Adapters.Grpc/Services/MedinillaGrpc.cs` implements `OcppService`; `Ocpp16Grpc.cs` implements `Ocpp16Service`. Each command RPC response other than `FetchExecutedCommands` carries a generated `correlation_id` (the OCPP message id; `ListStoredConfiguration` generates one without sending a CALL) and an `Error { has_error, message }`. Command failures are returned in `Error`; `QueryService` and `ProvisioningService` calls use gRPC status codes instead.

### `OcppService`

- `SetVariables`, `GetVariables` and `GetBaseReport` resolve the keyed `IOcppCallRouter` (`ocpp2.0.1`) and call `SubmitCallAsync`. A charger connected with another protocol is refused by the router with an `OcppProtocolNotSupportedException` naming the protocol.
- `RequestStartTransaction`, `RequestStopTransaction` and `Reset` resolve `IChargerCommandService`. It reads the charger's route (`ChargerNotConnectedException` when absent) and resolves the keyed `IChargerOperations` for `route.Protocol` (`OcppProtocolNotSupportedException` when no operations are registered). Both protocols register operations. For a start, `IChargerOperations.CheckStart` validates the request before the token is issued, then `StartAsync` submits through the keyed router for the protocol; the router refuses to send if the route protocol changed. Stop and reset follow the same route resolution and router check.
- `FetchExecutedCommands` reads rows through `ICommandExecutionService.FetchExecutionsForCharger` and returns each as `CommandExecution` with `client_identifier`, `action_name`, `error`, `error_message` (empty string when null), `correlation_id` (the stored message id) and `completed` (the stored `Completed` flag). It does not contact the charger; an unknown charger returns an empty list.

Reset types:

| gRPC `ResetType` | OCPP 2.0.1 | OCPP 1.6 |
| --- | --- | --- |
| `GRACEFUL` (and unspecified) | `Reset` type `Immediate` | `Reset` type `Soft` |
| `WHEN_IDLE` | `Reset` type `OnIdle` | Not supported (`InvalidChargerCommandException`) |
| `FORCED` | Not supported (`InvalidChargerCommandException`) | `Reset` type `Hard` |

OCPP 2.0.1 accepts an optional `evse_id` for start and reset and rejects `connector_id` on start. OCPP 1.6 rejects `evse_id` on start and reset; on start `connector_id` is optional but must be at least 1 when set; on stop `transaction_id` must be a positive whole number.

All `OcppService` commands catch `ChargerNotConnectedException` and return an `Error` (`has_error = true`) whose `message` is a serialised OCPP `CALLERROR` with code `GenericError`, message id `-1` and a `NotConnected:` prefix; the response keeps the generated `correlation_id`. `OcppProtocolNotSupportedException` and `InvalidChargerCommandException` return their message. Other exceptions return their message except `RequestStartTransaction`: it maps a blank `client_identifier`, invalid `authorization_user_id` and invalid `duration_seconds` to its own messages before calling the command service, maps `AuthorizationUserNotFoundException` to `"Authorization user not found for this charging station."`, a missing station to `"Charging station not found."`, and unexpected failures to `"Unable to start transaction due to an internal error."`.

### `Ocpp16Service`

`src/Core/Medinilla.Adapters.Grpc/Services/Ocpp16Grpc.cs` implements `Ocpp16Service`. Every response carries a generated `correlation_id` and `Error`. Every call delegates to `IOcpp16ConfigurationOperations`. Except `ListStoredConfiguration`, the calls submit through the keyed 1.6 router and return before the charger replies; the reply updates the command audit row.

| Call | Behaviour |
| --- | --- |
| `GetConfiguration` | Accepts an optional `key` list (empty asks all; each key must be non-blank and at most 50 characters). Sends OCPP 1.6 `GetConfiguration`. The reply stores reported keys in `core_ocpp16_configuration_keys` (key at most 50 characters, value at most 500; `AuthorizationKey` is ignored) and removes keys reported as unknown unless the same key is also reported. |
| `ChangeConfiguration` | `key` must be non-blank and at most 50 characters, `value` at most 500. Rejects `AuthorizationKey` (case-insensitive, trimmed) and directs the caller to `RotateAuthorizationKey`. Stores a pending change keyed by message id (pending rows older than one day are pruned) and removes it when submit fails or any reply arrives. `Accepted` stores the key/value; `RebootRequired` stores it with `reboot_required = true`; any other status records a failed execution. A CALLERROR reply records only the error code (for timeout and disconnect errors, `GenericError`), not its description. |
| `UnlockConnector` | Requires `connector_id >= 1`. Sends `UnlockConnector`; the command is recorded as failed unless the status is `Unlocked`. |
| `ChangeAvailability` | Requires `connector_id >= 0` and `type` `INOPERATIVE` or `OPERATIVE`. Sends `ChangeAvailability`; the command is recorded as failed unless the status is `Accepted` or `Scheduled`. |
| `ClearCache` | Sends `ClearCache`; the command is recorded as failed unless the status is `Accepted`. |
| `ListStoredConfiguration` | Reads stored keys for the charger from PostgreSQL, sorted by normalized key and excluding `AuthorizationKey`; returns `key`, optional `value`, `read_only`, `reboot_required` and `updated_at`. It does not contact the charger, and an unknown charger returns an empty list without an error. `reboot_required` is cleared when the charger's next 1.6 `BootNotification` is accepted. |
| `RotateAuthorizationKey` | Generates a 20-byte key and sends OCPP 1.6 `ChangeConfiguration` for `AuthorizationKey` with the lower-case hex value; it is audited under the action `ChangeConfiguration`. See below. |

`RotateAuthorizationKey` calls `EnsureReachableAsync` before storing any rotation state, so a missing route or a charger on another protocol fails without a pending rotation; a protocol mismatch also records a failed `ChangeConfiguration` audit row. `StartRotationAsync` stores the pending key hash and bumps the credential `Version`; it throws `ProvisioningConflictException` when a rotation is already pending and `replace_pending` is false, or when the credential is revoked. If submitting fails with `ChargerNotConnectedException` or `OcppProtocolNotSupportedException`, the pending rotation is cancelled. Promotion on an `Accepted` reply or a pending-key login, cancellation on `Rejected`/`NotSupported`, and how other statuses and CALLERROR replies leave the pending rotation in place are in [Charger Authentication → Key rotation](./charger-authentication.md#key-rotation-ocpp-16). `replace_pending = true` overwrites an existing pending rotation. If the charger already switched to the replaced pending key but Core has not promoted it, Core no longer accepts that key, and the charger can be locked out until a new key is installed or `SetChargerPassword` sets a new password. Use `replace_pending` only when the charger lost that key.

`Ocpp16Service` failures return `Error` (`has_error = true`) rather than gRPC status codes. `ChargerNotConnectedException` uses the serialised `CALLERROR` with message id `-1` and the `NotConnected:` prefix, and the response keeps the generated `correlation_id`; `OcppProtocolNotSupportedException`, `ProvisioningConflictException`, `InvalidChargerCommandException` and other exceptions return their message; `AggregateRootNotFoundException` returns `"Charging station not found."`. `ListStoredConfiguration` catches failures and returns the exception message.
