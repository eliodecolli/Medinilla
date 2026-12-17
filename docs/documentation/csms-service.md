---
title: CSMS Service
description: Work queue consumer, stateless router and command dispatch paths.
sidebar_position: 9
---

# CSMS Service

Project: `Medinilla.Core.Service` (host); core library `Medinilla.Core.Ocpp201`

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

`DispatchAsync(CoreMessage message)` creates a DI scope, parses `QueuedMessageRequest`, and dispatches its `Comms` payload to the keyed `IOcppCallRouter` for `Comms.Protocol` (defaulting to `ocpp2.0.1` when empty):

| `CommsMessageType` | Router call |
| --- | --- |
| `OcppFrame` | `HandleFrameAsync(new IngressFrame(request.ClientIdentifier, comms.ConnectionIdentifier, request.RoutingKey, comms.ConnectedAtUnixMs, comms.Payload.ToByteArray()))` |
| `ClientConnect` | `HandleConnectAsync(request.ClientIdentifier, new ChargerConnection(request.RoutingKey, comms.ConnectionIdentifier, comms.ConnectedAtUnixMs))` |
| `ClientDisconnect` | `HandleDisconnectAsync(request.ClientIdentifier, comms.ConnectionIdentifier)` |
| Anything else | Logged and dropped |

An envelope without `Payload` is logged and dropped. Exceptions are caught and logged per message so malformed envelopes do not stop the worker.

## Call router

`Medinilla.Core.Abstractions/IOcppCallRouter.cs` and `Medinilla.Core.Ocpp201/v1/OcppCallRouter.cs`

`OcppCallRouter` implements `IOcppCallRouter` and is registered keyed by `OcppProtocols.Ocpp201` (`"ocpp2.0.1"`) by `AddOcpp201()`. The interface lives in `Medinilla.Core.Abstractions`. The router is stateless about sequencing: it keeps no lanes and no queues. Transports, the dispatcher and gRPC call it directly.

| Method | Behaviour |
| --- | --- |
| `HandleFrameAsync(frame)` | Parses the OCPP frame. CALL: observes the charger location from the frame, then validates, executes the action and sends the reply. CALLRESULT/CALLERROR: routes the outbound reply, without touching the location store. Other message types get a `MessageTypeNotSupported` CALLERROR. |
| `HandleConnectAsync(chargerId, connection)` | `IChargerLocationStore.ObserveAsync(chargerId, connection, ct, bypassRefreshThrottle: true)`. No lane work. |
| `HandleDisconnectAsync(chargerId, connectionId)` | Removes the location only if it still belongs to this connection; un-boots the charger when the removed connection was the live one or no location remains. No lane work. |
| `SubmitCallAsync(chargerId, request)` | Checks the charger location exists, registers the audit row, adds the routing-table entry and sends the CALL directly through `IChargerTransport`. |

The router records the charger location only for CALL frames and connect operations. Replies (CALLRESULT/CALLERROR), including the synthetic CALLERRORs produced by the gateway sequencer, never touch the location store.

### Location store behaviour

`IChargerLocationStore` (`Medinilla.Core.Abstractions/Sequencing/IChargerLocationStore.cs`) has `GetAsync`, `ObserveAsync` and `TryRemoveAsync`.

- `RedisChargerLocationStore` (`Transport.Redis/Core/RedisChargerLocationStore.cs`) stores `medinilla.ocpp.location.{chargerId}` as `routingKey|connectionId|connectedAtUnixMs` with a 5-minute TTL (`OcppSequencing.LocationTtl`). `ObserveAsync` applies a per-process refresh throttle (`OcppSequencing.LocationRefreshInterval`, 60 seconds) unless `bypassRefreshThrottle` is set; the newest `ConnectedAtUnixMs` wins and a stale connection is not written. `TryRemoveAsync` removes only when the stored connection id matches.
- `InMemoryChargerLocationStore` (`Transport.InProcess/Sequencing/InMemoryChargerLocationStore.cs`) keeps the same newest-connection-wins and owner-only-remove rules in memory; it has no refresh throttle.
- Connect calls `ObserveAsync` with the refresh throttle bypassed. A CALL frame calls `ObserveAsync` with the throttle; a stale connection is logged at debug and the frame is still handled. Replies never call it.

### Inbound call path

An inbound CALL arrives through `HandleFrameAsync`. The router observes the location, parses the CALL, validates the action, runs it and sends the encoded `Result` or `Error` through `IChargerTransport`, using the location store's current connection. If the action is unknown or validation fails it returns the matching OCPP error; if the action throws it sends `InternalError`. A reply send failure is logged. The reply is sent directly and never goes through the work queue.

Per-connection ordering at the gateway keeps one inbound CALL in flight per socket. Core itself has no lane checks and no special handling for re-sent CALLs. The gateway queues extra inbound CALLs in memory and answers with `CALLERROR` (`GenericError`, `"Inbound queue full."`) when its queue limit is reached.

### Outbound call path

`SubmitCallAsync` looks up `IChargerLocationStore.GetAsync(chargerId)`; a missing location throws `ChargerNotConnectedException`. It then calls `ICommandExecutionService.RegisterExecution(chargerId, messageId, action)`, adds `messageId → action` to the routing table (`OcppSequencing.RoutingEntryTtl`, 1 hour) and sends the payload to the location store's current connection through `IChargerTransport.SendAsync`. All of this happens in the caller's request path; there is no outbound work-queue envelope.

If adding the routing entry or sending throws, the router logs it, calls `SetExecutionResult` with `Error = true` and `ErrorMessage = "Error contacting charging station"`, removes the routing entry and rethrows.

Per-connection outbound ordering at the gateway sends one CALL at a time to each socket. Extra outbound CALLs are queued in gateway memory without a length limit.

### Outbound response path

A charger CALLRESULT or CALLERROR is an outbound response. `HandleFrameAsync` does not observe the location store; it calls `HandleOutboundReplyAsync` directly.

`HandleOutboundReplyAsync` looks up the action in the routing table. If the entry is missing it logs an error and returns. Otherwise it removes the entry, then:

- CALLRESULT: resolves the command with `IOcppChargerCommandFactory`, runs `HandleResponse`, and writes the audit result from its `ExecutionOutcome`. Missing commands, throwing commands and unreadable payloads close the audit row with an error.
- CALLERROR: writes the audit result with `Error = true` and the OCPP error description.

The gateway sequencer drops replies that do not match the in-flight id before they reach Core. Synthetic CALLERRORs for timeouts and disconnects carry the original message id, reach Core through the normal inbound path, and close the audit row with `"Timed out"` or `"Error contacting charging station"`.

### Timeouts and disconnect at the edge

`Medinilla.Sequencing` owns lane state in the gateway process. `SequencingTimeoutSweeper` runs every `Ocpp:Sequencing:SweepInterval` and clears lanes that have stayed busy longer than `Ocpp:Sequencing:CallTimeout`:

- Inbound timeout: clears the inbound lane and hands over to the next queued inbound CALL.
- Outbound timeout: clears the outbound lane, sends a synthetic CALLERROR `GenericError` / `"Timed out"` to Core for the timed-out id, and hands over to the next queued outbound CALL.
- Disconnect: sends a synthetic CALLERROR `GenericError` / `"Error contacting charging station"` to Core for the in-flight and queued outbound CALLs, drops queued inbound CALLs, then forwards the disconnect.

Core never sweeps lanes. See [Sequencing](./sequencing.md).

### Reply addressing

Replies and outbound calls always use the location store's current connection for the charger. Only when the store has no entry do inbound replies fall back to the frame's routing key and connection id. Outbound calls have no frame, so with no location they fail with `ChargerNotConnectedException` on submit. A reply to a queued CALL from a connection that has since been replaced goes to the new connection; that consequence is accepted.

## Exception

`Medinilla.Core.Ocpp201/v1/Exceptions/ChargerNotConnectedException.cs`

```csharp
public sealed class ChargerNotConnectedException(string clientIdentifier)
    : Exception($"Charger '{clientIdentifier}' is not connected to any instance.")
{
    public string ClientIdentifier { get; } = clientIdentifier;
}
```

## Command execution audit

Outbound calls are audited through `ICommandExecutionService` (`Medinilla.Core.Ocpp201/Interfaces/Services/ICommandExecutionService.cs`):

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
| `Medinilla.Core.Ocpp201/DataTypes/Core/ExecutionResult.cs` | `public sealed record ExecutionResult(string MessageId, string ActionName, bool Error, string? ErrorMessage)` |
| `Medinilla.Core.Ocpp201/DataAccess/Relational/Models/Audit/CommandExecution.cs` | EF entity; mapped to table `core_command_executions` with an index on `MessageId` |
| `Medinilla.Core.Ocpp201/DataAccess/Relational/UnitOfWork/CommandExecutionUnitOfWork.cs` | `CreateExecution` / `FetchExecution` / `FetchExecutions` |
| `Medinilla.Core.Ocpp201/v1/Services/CommandExecutionService.cs` | `ICommandExecutionService` implementation |

## Query service

`Medinilla.Adapters.Grpc/Services/MedinillaQueryGrpc.cs` exposes `GetCharger` and `ListChargers`; `AddGrpcAdapter()` registers the gRPC services (`MedinillaGrpc` and `MedinillaQueryGrpc`) and `MapGrpcAdapter()` maps both.

`IChargerService` returns `ChargerReadModel` / `IReadOnlyList<ChargerReadModel>` from
`Medinilla.Core.Ocpp201/Contracts`. `ChargerService` (`Medinilla.Core.Ocpp201/v1/Services/ChargerService.cs`) materializes the connector list, including the
`ConnectorType` variable, so the read model carries no EF entity, navigation property, or
deferred query.

`Medinilla.Adapters.Grpc/Mapping/query/ChargerMapping.cs` — `MedinillaMapping.MapCharger` is a pure read-model → protobuf mapper: it
only converts in-memory values and formats timestamps.

A missing charger surfaces as `ChargerNotFoundException` (owned by `Medinilla.Core.Ocpp201`), which
`MedinillaQueryGrpc.GetCharger` translates to an `RpcException` with `StatusCode.NotFound`.
Blank `client_identifier` remains `InvalidArgument`; `ListChargers` rejects a missing or invalid `account_id` with `InvalidArgument`.

## gRPC mapping

`Medinilla.Adapters.Grpc/Services/MedinillaGrpc.cs` resolves the keyed `IOcppCallRouter` (`ocpp2.0.1`) for command RPCs (`SetVariables`, `GetVariables`, `GetBaseReport`, `Reset`, `RequestStartTransaction`, `RequestStopTransaction`) and calls `SubmitCallAsync`. It catches `ChargerNotConnectedException` and returns an `Error` (`HasError = true`) whose `Message` is a serialised OCPP `CALLERROR` with code `GenericError` and a `NotConnected:` prefix. Other exceptions are also caught and returned as an `Error` with `HasError = true`: the five simpler commands use the exception message, while `RequestStartTransaction` maps validation, authorization and not-found failures to its own messages and a generic internal-error message, all with the correlation id.
