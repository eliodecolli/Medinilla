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

`Medinilla.Transport.Redis/Core/RedisWorkQueueWorker.cs`

```csharp
internal sealed class RedisWorkQueueWorker(
    ICoreMessageSource messageSource,
    CoreMessageDispatcher dispatcher,
    ILogger<RedisWorkQueueWorker> logger) : BackgroundService
```

`ExecuteAsync` loops on `messageSource.ReceiveAsync(stoppingToken)` and dispatches each non-null message with `_ = Task.Run(() => dispatcher.DispatchAsync(message))`. Cancellation ends the loop; receive errors are logged and the loop continues. The core host opts in with `AddRedisWorkQueueWorker()`.

`Core/ICoreMessageSource.cs`

```csharp
public abstract record CoreMessage;
public sealed record WorkQueueMessage(byte[] Envelope) : CoreMessage;

public interface ICoreMessageSource
{
    Task<CoreMessage?> ReceiveAsync(CancellationToken ct);
}
```

## Work queue consumer

`Core/RedisCoreMessageSource.cs` — `internal sealed class RedisCoreMessageSource`

Reads only `options.WorkQueue` (`medinilla.core.request`) through `IReceiver` and returns a `WorkQueueMessage` for each envelope. There is no second list and no queue alternation. The work queue was renamed from the old ingress name; the list name `medinilla.core.request` is unchanged.

`Core/CoreMessageDispatcher.cs` — `public sealed class CoreMessageDispatcher`

`DispatchAsync(CoreMessage message)` creates a DI scope, parses `QueuedMessageRequest`, and handles a credential lookup first: an envelope with `CredentialRequest` goes to `RedisCredentialRequestHandler` before the payload/protocol check and returns. Otherwise it dispatches its `Comms` payload to the keyed `IOcppCallRouter` for `Comms.Protocol`. An envelope with an empty protocol, or a protocol with no registered router, is logged at error level and dropped; there is no default protocol.

| Message | Handler |
| --- | --- |
| `CredentialRequest` | `RedisCredentialRequestHandler.HandleAsync`: reads the credential through `IChargerCredentialSource` (PostgreSQL), fills the Redis cache on `Found`, and replies with `CredentialReply` on the request routing key. Unknown chargers are not cached. See [Charger Authentication](./charger-authentication.md#credential-lookup-and-the-redis-cache) |
| `CommsMessageType.OcppFrame` | Router call `HandleFrameAsync(new IngressFrame(request.ClientIdentifier, comms.ConnectionIdentifier, request.RoutingKey, comms.Payload.ToByteArray()))` |
| `CommsMessageType.ClientConnect` | Logged at debug and ignored (legacy gateways may still send it) |
| `CommsMessageType.ClientDisconnect` | `HandleDisconnectAsync(request.ClientIdentifier, comms.ConnectionIdentifier)` |
| Anything else | Logged and dropped |

An envelope without `Payload` is logged and dropped. Exceptions are caught and logged per message so malformed envelopes do not stop the worker.

## Call router

`Medinilla.Core.Abstractions/IOcppCallRouter.cs` and `src/Core/Medinilla.Core/Routing/OcppCallRouter.cs`

`OcppCallRouter` lives in the kernel namespace `Medinilla.Core.Routing` and implements `IOcppCallRouter`. `AddOcpp201()` registers the 2.0.1 `OcppProtocolProfile` through `AddOcppProtocol` for `OcppProtocols.Ocpp201` (`"ocpp2.0.1"`), and `AddOcpp16()` registers the 1.6 profile for `OcppProtocols.Ocpp16` (`"ocpp1.6"`). `AddOcppProtocol` registers the profile, `OcppCallRouter`, `IOcppActionsFactory` and `IOcppChargerCommandFactory` keyed by the protocol name; each module registers its own actions and commands under the same key. The interface lives in `Medinilla.Core.Abstractions`. The router is stateless about sequencing: it keeps no lanes and no queues. Transports, the dispatcher and gRPC call it directly.

| Method | Behaviour |
| --- | --- |
| `HandleFrameAsync(frame)` | Parses the OCPP frame. CALL: validates, executes the action and sends the reply via the route table (falling back to the frame's routing key and connection id, with the router's own protocol, when there is no route). CALLRESULT/CALLERROR: routes the outbound reply. Other message types get a `MessageTypeNotSupported` CALLERROR when `OcppProtocolProfile.ReplyToUnknownMessageType` is true and are ignored otherwise. An invalid CALL with a readable message id gets the profile's format error CALLERROR (`FormatViolation` for 2.0.1, `FormationViolation` for 1.6); without one it is logged and dropped. Invalid replies are logged and dropped. |
| `HandleDisconnectAsync(chargerId, connectionId)` | Does nothing. A disconnect leaves `RegistrationStatus` unchanged, so a charger can reconnect without a new `BootNotification`. |
| `SubmitCallAsync(chargerId, request)` | Reads the route (`ChargerNotConnectedException` when absent). If the route protocol differs from the router profile, records the command as failed with an error naming both protocols and throws `OcppProtocolNotSupportedException` without sending. Otherwise registers the audit row, adds the routing-table entry and sends the CALL directly through `IChargerTransport`. |

The router only reads the route table (`IChargerRouteTable.GetAsync`). `ChargerService` reads it to fill `connected` and `protocol`, with one `GetManyAsync` call per page. Replies (CALLRESULT/CALLERROR), including the synthetic CALLERRORs produced by the socket's queue, never write the route table.

### Charger route table

`IChargerRouteTable` (`Medinilla.Core.Abstractions/Sequencing/IChargerRouteTable.cs`) has `GetAsync`, `GetManyAsync`, `RegisterAsync`, `RefreshAsync` and `UnregisterAsync`, using `ChargerRoute(RoutingKey, ConnectionId, Protocol)`.

- `RedisChargerRouteTable` (`Transport.Redis/Core/RedisChargerRouteTable.cs`) stores `medinilla.ocpp.route.{chargerId}` as `routingKey|connectionId|protocol` with a 90-second TTL (`OcppSequencing.RouteTtl`). A value that does not parse as three non-empty parts counts as no route. `RegisterAsync` sets the value unconditionally. `RefreshAsync` extends the TTL only if the stored value is still equal to the route (including the protocol); if that condition fails, it re-creates the key only when it is missing. `UnregisterAsync` deletes the key only when the stored value matches the route (including the protocol). The gateway owns writes: `RedisChargerIngress` registers on connect and unregisters on disconnect, and `GatewayRouteKeeper` refreshes tracked routes every 30 seconds (`OcppSequencing.RouteRefreshInterval`). Core only calls `GetAsync` and `GetManyAsync`.
- `InMemoryChargerRouteTable` (`Transport.InProcess/Sequencing/InMemoryChargerRouteTable.cs`) keeps the same rules in memory: unconditional register, refresh only re-creates a missing key (never overwrites a newer route), and unregister only removes a matching route. `InProcessChargerIngress` registers the route on connect and unregisters it on disconnect before calling the router. There is no keeper or expiry.

### Inbound call path

An inbound CALL arrives through `HandleFrameAsync`. The router parses the CALL, validates the action, runs it and sends the encoded `Result` or `Error` through `IChargerTransport`, using the route table's current route or the frame's routing key and connection id when there is no route. If the action is unknown or validation fails it returns the matching OCPP error; if the action throws it sends `InternalError`. A reply send failure is logged. The reply is sent directly and never goes through the work queue.

Per-socket ordering at the gateway keeps one inbound CALL in flight per socket. Core itself has no lane checks and no special handling for re-sent CALLs. The socket's queue buffers extra inbound CALLs in memory and returns a `CALLERROR` (`GenericError`, `"Inbound queue full."`) for the socket to write when its queue limit is reached.

### Outbound call path

`SubmitCallAsync` looks up `IChargerRouteTable.GetAsync(chargerId)`; a missing route throws `ChargerNotConnectedException`. It then calls `ICommandExecutionService.RegisterExecution(chargerId, messageId, action)`, adds `messageId → action` to the routing table (`OcppSequencing.RoutingEntryTtl`, 1 hour) and sends the payload to the route's connection through `IChargerTransport.SendAsync`. All of this happens in the caller's request path; there is no outbound work-queue envelope.

If adding the routing entry or sending throws, the router logs it, calls `SetExecutionResult` with `Error = true` and `ErrorMessage = "Error contacting charging station"`, removes the routing entry and rethrows.

Per-socket outbound ordering at the gateway sends one CALL at a time to each socket. Extra outbound CALLs are queued in the socket's queue in gateway memory without a length limit.

### Outbound response path

A charger CALLRESULT or CALLERROR is an outbound response. `HandleFrameAsync` does not read the route table; it calls `HandleOutboundReplyAsync` directly.

`HandleOutboundReplyAsync` looks up the action in the routing table. If the entry is missing it logs an error and returns. Otherwise it removes the entry, then:

- CALLRESULT: resolves the command with `IOcppChargerCommandFactory`, runs `HandleResponse`, and writes the audit result from its `ExecutionOutcome`. Missing commands, throwing commands and unreadable payloads close the audit row with an error.
- CALLERROR: writes the audit result with `Error = true` and the OCPP error description.

The socket's queue drops replies that do not match the in-flight id before they reach Core. Synthetic CALLERRORs for timeouts and disconnects carry the original message id, reach Core through the normal inbound path, and close the audit row with `"Timed out"` or `"Error contacting charging station"`.

### Timeouts and disconnect at the edge

`Medinilla.Sequencing` owns lane state in each socket's `OcppJMessageQueue` in the gateway process. `ChargerSocket` runs a `PeriodicTimer` for `Ocpp:Sequencing:SweepInterval` (when positive) and applies `queue.Sweep()` on each tick; `Sweep` clears lanes that have stayed busy longer than `Ocpp:Sequencing:CallTimeout`:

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
| `RegisterExecution` | `OcppCallRouter.SubmitCallAsync` | Inserts a `CommandExecution` row (`Completed = false`, `Error = false`, `StartTime = UtcNow`) |
| `SetExecutionResult` | `OcppCallRouter` on send/routing failure and on replies, including synthetic CALLERRORs for timeouts and disconnects | Updates the row by `MessageId` (`Completed = true`, `Error`, `ErrorMessage`, `EndTime = UtcNow`) |
| `FetchExecutionsForCharger` | `MedinillaGrpc.FetchExecutedCommands` | Reads back the rows for a charger |

The full state machine and per-handler rules live in [Message Flows → Command audit](./message-flows.md#command-audit).

Implementation pieces:

| File | Role |
| --- | --- |
| `src/Core/Medinilla.Core/Services/ExecutionResult.cs` | `public sealed record ExecutionResult(string MessageId, string ActionName, bool Error, string? ErrorMessage)` |
| `src/Core/Medinilla.Core/DataAccess/Relational/Models/Audit/CommandExecution.cs` | EF entity; mapped to table `core_command_executions` with an index on `MessageId` |
| `src/Core/Medinilla.Core/Services/CommandExecutionService.cs` | `ICommandExecutionService` implementation; reads and writes `CommandExecution` through `MedinillaOcppDbContext` |

## Registration, tokens and transactions

- `ChargingStation.RegistrationStatus` is `Pending`, `Accepted` or `Rejected`. `BootNotification` sets it to `Accepted`. Until then the router refuses every other CALL with `SecurityError`.
- Tokens are matched on `IdToken.NormalizedToken` (trimmed, upper case), so case does not matter. Remote start tokens are 20 random base32 characters.
- Transactions live in `Transaction` (`core_transactions`). `Number` is a positive, database-generated, unique transaction ID; OCPP 1.6 returns it on `StartTransaction` and has no `WireId`. OCPP 2.0.1 stores the charger's ID in `WireId`. The public ID in webhooks is `WireId`, or `Number` as text when `WireId` is null.
- A `Transaction` keeps the presented token and optional matched token even when authorization fails, the stored `AuthorizationStatus`, nullable `StartedAt`/`MeterStartWh` and `EndedAt`/`MeterStopWh`, `EnergyWh` (1.6: stop minus start; 2.0.1: calculated from samples), `StopReason`/`RawStopReason`, `StopToken`, `IdConfirmed`, the `StartKey`/`StopKey` retry keys and a `Version` concurrency token. `Transaction` rows and `TransactionSample` rows are linked optionally, so readings outside a transaction are still stored.
- `TransactionSample` deduplicates by station, optional transaction, optional EVSE/connector, timestamp, measurand, location, context and phase; a repeated reading is skipped, a differing value keeps the first and logs a warning. Units are normalised to base units (`kWh` to `Wh`, `kW` to `W`, `kvarh` to `varh`, and so on).
- 2.0.1 `TransactionEvent` rows stay in the 2.0.1 module and are deduplicated by station, transaction ID and sequence number. Its transaction service stores every non-replayed event whatever the authorization result.
- OCPP 1.6 `StartTransaction` always stores the transaction and returns an integer ID and the real authorization status. A retry with the same connector, normalised `idTag`, timestamp and `meterStart` returns the original ID and stored status without another check or webhook. An older open transaction on the same connector is marked `SupersededByNewStart`.
- OCPP 1.6 `MeterValues` links a known positive ID (also after stop) and sets `IdConfirmed`; absent, zero or unknown IDs store samples without a transaction; `-1` links only when exactly one open, unconfirmed transaction on that connector fits.
- OCPP 1.6 `StopTransaction` ends a known open transaction, sets `EnergyWh` and the stop reason (default `Local`), and clears `SupersededByNewStart`/`PossibleMissedStop`. A repeated stop keeps the first end; different values set `ConflictingStop` without a second webhook. An unknown positive ID is stored once as an unmatched transaction with `UnknownTransactionId`. `-1` merges only when the message carries an `idTag` matching exactly one open candidate whose real ID was never confirmed; otherwise it stores an unmatched `StopWithoutId` transaction and, if exactly one candidate fitted, flags that candidate `PossibleMissedStop`. A merged or linked `-1` stop never sets `IdConfirmed`.
- Unique indexes on `(ChargingStationId, WireId)`, `(ChargingStationId, StartKey)`, `(ChargingStationId, StopKey)`, `Number` and the sample natural key protect retries and parallel replicas. `ConflictRetry` clears the change tracker and reruns the work up to five attempts after a unique violation or concurrency conflict.

### Review reasons

`Transaction.ReviewReason` is set when a record is incomplete or conflicting:

| Review reason | Meaning |
| --- | --- |
| `ConflictingStop` | A later stop for the same transaction differs in time or `meterStop`; the first end is kept. |
| `MeterWentBackwards` | `meterStop` is below `meterStart`; `EnergyWh` stays null. |
| `PossibleMissedStop` | A `-1` stop named exactly one open candidate but its `idTag` was missing or different. |
| `StopWithoutId` | A `-1` stop could not be merged (no `idTag`, no candidate, or several candidates); stored unmatched. |
| `SupersededByNewStart` | A newer start on the same connector arrived while this transaction was open. |
| `UnknownTransactionId` | A stop named an unknown positive transaction ID; stored unmatched. |

### Transaction webhooks

`transaction.started` and `transaction.ended` are emitted once per transaction after the commit, from a `TransactionLifecycleSnapshot`. `TransactionLifecycleEvent` carries `charger_id`, `account_id`, the public `transaction_id`, `timestamp` (start time for started, end time for ended), optional `consumption_wh` when energy is known, and optional `review_reason` when the transaction was flagged. Retried starts/stops, conflicting stops and duplicate samples emit no additional lifecycle event. Unauthorized 1.6 starts still emit `transaction.started` and are stored. Unmatched stops emit `transaction.ended` with a review reason and no consumption.

## Query service

`Medinilla.Adapters.Grpc/Services/MedinillaQueryGrpc.cs` exposes `GetCharger` and `ListChargers`; `AddGrpcAdapter()` registers the gRPC services (`MedinillaGrpc`, `MedinillaQueryGrpc` and `ProvisioningGrpc`) and `MapGrpcAdapter()` maps them all.

`IChargerService` returns `ChargerReadModel` / `IReadOnlyList<ChargerReadModel>` from `Medinilla.Core/Services/`.
`ChargerService` (`src/Core/Medinilla.Core/Services/ChargerService.cs`) materializes the connector list, including the
`ConnectorType` variable, so the read model carries no EF entity, navigation property, or
deferred query.

`Medinilla.Adapters.Grpc/Mapping/query/ChargerMapping.cs` — `MedinillaMapping.MapCharger` is a pure read-model → protobuf mapper: it
only converts in-memory values and formats timestamps.

A missing charger surfaces as `ChargerNotFoundException` (owned by `Medinilla.Core`), which
`MedinillaQueryGrpc.GetCharger` translates to an `RpcException` with `StatusCode.NotFound`.
Blank `client_identifier` remains `InvalidArgument`; `ListChargers` rejects a missing or invalid `account_id` with `InvalidArgument`.

The gRPC contracts carry the connector and station status fields:

- `Connector.evse_id` is `optional`; it is unset for a connector reported without an EVSE. `Connector` also carries optional `error_code`, `vendor_error_code`, `vendor_id` and `info`.
- `Charger` carries optional `status`, `error_code`, `vendor_error_code`, `vendor_id` and `info`, plus `status_updated_at` (unset until a station status is reported).
- `Charger.protocol` is the route's negotiated subprotocol (`ocpp2.0.1` or `ocpp1.6`); it is empty while the charger is disconnected.
- `Charger.latest_boot_notification_reason` is empty when the charger booted without a reason.

## Connector status and boot webhook fields

`StatusNotificationEvent` carries `connector_id`, `connector_status` and `timestamp`, and optional `evse_id`, `error_code`, `vendor_error_code`, `vendor_id` and `info`. A station status report has `connector_id = 0` and no `evse_id`; a connector reported without an EVSE also has no `evse_id`. Fault fields are present only while the charger reports them; a later report clears them.

`BootupEvent.boot_reason` is optional and omitted when the charger supplied no boot reason.

## Provisioning gRPC

`Medinilla.Adapters.Grpc/Services/ProvisioningGrpc.cs` exposes `ProvisioningService` with `CreateAccount`,
`CreateCharger`, `SetChargerPassword` and `RevokeChargerCredential`. It delegates to the scoped
`IChargerProvisioningService` (`ChargerProvisioningService`), maps duplicate identities to
`AlreadyExists`, unknown account or charger to `NotFound`, concurrency conflicts to `Aborted`, argument
errors to `InvalidArgument`, and returns `propagated = false` when the notifier fails after the commit.
**The gRPC API itself has no authentication** and now returns charger passwords, so it must stay on a
private network. Input formats, status codes and propagation details are in
[Charger Authentication](./charger-authentication.md#provisioning-over-grpc).

## gRPC mapping

`Medinilla.Adapters.Grpc/Services/MedinillaGrpc.cs` handles two command paths:

- `SetVariables`, `GetVariables` and `GetBaseReport` resolve the keyed `IOcppCallRouter` (`ocpp2.0.1`) and call `SubmitCallAsync`. A charger connected with another protocol is refused by the router with an `OcppProtocolNotSupportedException` naming the protocol.
- `RequestStartTransaction`, `RequestStopTransaction` and `Reset` resolve `IChargerCommandService`. It reads the charger's route (`ChargerNotConnectedException` when absent) and resolves the keyed `IChargerOperations` for `route.Protocol` (`OcppProtocolNotSupportedException` when the protocol has no operations; `ocpp1.6` has none yet). It issues the start token only after resolving operations. The 2.0.1 `ChargerOperations` submits through the keyed 2.0.1 router, which refuses to send if the route protocol changed.

All commands catch `ChargerNotConnectedException` and return an `Error` (`HasError = true`) whose `Message` is a serialised OCPP `CALLERROR` with code `GenericError` and a `NotConnected:` prefix. Other exceptions are also caught and returned as an `Error` with `HasError = true`, including `OcppProtocolNotSupportedException` with its message naming the protocol: the simpler commands use the exception message, while `RequestStartTransaction` maps validation, authorization and not-found failures to its own messages and a generic internal-error message, all with the correlation id.
