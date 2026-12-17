---
title: CSMS Service
description: Request queue consumer, router and command dispatch paths.
sidebar_position: 9
---

# CSMS Service

Project: `Medinilla.Core.Service` (host); core library `Medinilla.Core.Ocpp201`

## Worker

`Medinilla.Transport.Redis/Core/RedisIngressWorker.cs`

```csharp
internal sealed class RedisIngressWorker(
    ICoreMessageSource messageSource,
    CoreMessageDispatcher dispatcher,
    ILogger<RedisIngressWorker> logger) : BackgroundService
```

`ExecuteAsync` loops on `messageSource.ReceiveAsync(stoppingToken)` and dispatches each non-null message with `_ = Task.Run(() => dispatcher.DispatchAsync(message))`. Cancellation ends the loop; receive errors are logged and the loop continues. The core host opts in with `AddRedisIngressWorker()`.

`Core/ICoreMessageSource.cs`

```csharp
public abstract record CoreMessage;
public sealed record ChargerReadyMessage(string ChargerId) : CoreMessage;
public sealed record IngressMessage(byte[] Envelope) : CoreMessage;

public interface ICoreMessageSource
{
    Task<CoreMessage?> ReceiveAsync(CancellationToken ct);
}
```

## Request queue consumer

`Core/RedisCoreMessageSource.cs` — `internal sealed class RedisCoreMessageSource`

Alternates the order of `options.IngressChannel` and `RedisOcppKeys.ReadyQueue` on each call, then calls `IReceiver.ReceiveAnyAsync(queues, ct)` so ingress envelopes and ready signals cannot starve each other. It returns `IngressMessage` for the ingress channel and `ChargerReadyMessage` (UTF-8 charger id) for the ready queue.

`Core/CoreMessageDispatcher.cs` — `public sealed class CoreMessageDispatcher`

`DispatchAsync(CoreMessage message)` creates a DI scope and switches on the message:

| Message | Dispatch |
| --- | --- |
| `ChargerReadyMessage` | Resolves the keyed `IOcppCallRouter` for `OcppProtocols.Ocpp201` and calls `DispatchReadyAsync(ready.ChargerId)` |
| `IngressMessage` | Parses `QueuedMessageRequest` and dispatches its `Comms` payload to the keyed router for `Comms.Protocol` (defaulting to `ocpp2.0.1` when empty) |

Ingress payload dispatch:

| `CommsMessageType` | Router call |
| --- | --- |
| `OcppFrame` | `HandleFrameAsync(new IngressFrame(request.ClientIdentifier, comms.ConnectionIdentifier, request.RoutingKey, comms.ConnectedAtUnixMs, comms.Payload.ToByteArray()))` |
| `ClientConnect` | `HandleConnectAsync(request.ClientIdentifier, new ChargerConnection(request.RoutingKey, comms.ConnectionIdentifier, comms.ConnectedAtUnixMs))` |
| `ClientDisconnect` | `HandleDisconnectAsync(request.ClientIdentifier, comms.ConnectionIdentifier)` |
| Anything else | Logged and dropped |

An envelope without `Payload` is logged and dropped. Exceptions are caught and logged per message so malformed envelopes do not stop the worker.

## Call router

`Medinilla.Core.Ocpp201/v1/OcppCallRouter.cs`

`OcppCallRouter` implements `IOcppCallRouter` and is registered keyed by `OcppProtocols.Ocpp201` (`"ocpp2.0.1"`) by `AddOcpp201()`.

| Method | Behaviour |
| --- | --- |
| `HandleConnectAsync(chargerId, connection)` | Observes the location (bypassing refresh throttle). Created or replaced clears non-matching active calls (`"Connection replaced"`) and signals ready; refreshed signals ready; stale is ignored. |
| `HandleFrameAsync(frame)` | Parses the OCPP-J frame. CALL runs an action under the inbound active key; CALLRESULT/CALLERROR routes the reply to the matching outbound command. |
| `HandleDisconnectAsync(chargerId, connectionId)` | Releases active calls for that connection (outbound marked failed with `"Error contacting charging station"`), removes the location if still owned, and un-boots the charger when no live connection remains. |
| `SubmitCallAsync(chargerId, request)` | Verifies the charger location exists, opens the audit row, and enqueues an outbound call. |
| `DispatchReadyAsync(chargerId)` | Claims and sends the next queued outbound call for the charger. |

### Inbound call path

`HandleInboundCallAsync` claims `TryActivateInboundAsync` with `ActiveCall(messageId, connectionId)`. If the lane is already held, it sends an OCPP `CALLERROR` (`GenericError`, `"Duplicate inbound CALL."`). Otherwise it executes the action and sends the encoded `Result` or `Error` through `IChargerTransport`. On successful handoff it releases the active key; if sending throws, the key is kept for its TTL.

### Outbound call path

`SubmitCallAsync` looks up `IChargerLocationStore.GetAsync(chargerId)`; a missing location throws `ChargerNotConnectedException`. It then calls `ICommandExecutionService.RegisterExecution(chargerId, messageId, action)` and `IOcppCallSequencer.EnqueueOutboundAsync(chargerId, new OutboundCall(messageId, action, payload))`. If enqueueing fails, it marks the execution failed with `"Error contacting charging station"` and rethrows.

`DispatchReadyAsync` loads the current location, calls `sequencer.TryClaimNextOutboundAsync(chargerId, connection.ConnectionId)`, adds `messageId → action` to `BaseOcppRoutingTable`, and sends the payload with `IChargerTransport.SendAsync(chargerId, connection, payload)`. On failure it marks the execution failed with `"Error contacting charging station"`, removes the routing entry, and releases the outbound active key.

### Sequencer

`Medinilla.Core.Ocpp201/v1/OcppCallSequencer.cs` implements `IOcppCallSequencer` over `ICallStateStore` and `IOutboundCallQueue`:

- `TryActivateInboundAsync` acquires the inbound active key.
- `EnqueueOutboundAsync` stores the call in the per-charger FIFO and signals ready.
- `TryClaimNextOutboundAsync` acquires the outbound key with a `claim:{guid}` placeholder, dequeues the next call, and swaps the placeholder for `messageId|connectionId`; if the swap loses the claim it puts the call back at the head.
- `ReleaseAsync` clears the key only when the expected call still matches; releasing outbound signals ready again when more calls are pending.
- `ScanActiveAsync` and `ScanStrandedOutboundAsync` feed the timeout sweeper.

### Timeout sweeper

`Medinilla.Core.Ocpp201/v1/OcppCallTimeoutSweeper.cs` implements `IOcppCallTimeoutSweeper.SweepAsync`:

1. Scans active calls in both directions; calls older than `OcppSequencing.CallDeadline` (90 seconds) are released.
2. For a timed-out outbound call, removes its routing entry and marks the execution failed with `"Timed out"`.
3. Re-signals ready for chargers whose outbound queue has items but no active outbound key.

`Medinilla.Core.Ocpp201/Workers/OcppCallTimeoutSweeperWorker.cs` drives it every `OcppSequencing.SweepInterval` (10 seconds). The host opts in with `AddOcppCallTimeoutSweeperWorker()`.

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
| `SetExecutionResult` | `OcppCallRouter` on enqueue/send failure, disconnect or replaced connection; `OcppCallTimeoutSweeper` on timeout; `OcppCallRouter` on every reply (from the command's `ExecutionOutcome` for a CALLRESULT) | Updates the row by `MessageId` (`Completed = true`, `Error`, `ErrorMessage`, `EndTime = UtcNow`) |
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

`Medinilla.Adapters.Grpc/Services/MedinillaGrpc.cs` catches `ChargerNotConnectedException` in the command RPCs (`SetVariables`, `GetVariables`, `GetBaseReport`, `Reset`, `RequestStartTransaction`, `RequestStopTransaction`) and returns an `Error` (`HasError = true`) whose `Message` is a serialised OCPP `CALLERROR` with code `GenericError` and a `NotConnected:` prefix. Other exceptions are also caught and returned as an `Error` with `HasError = true`: the five simpler commands use the exception message, while `RequestStartTransaction` maps validation, authorization and not-found failures to its own messages and a generic internal-error message, all with the correlation id.
