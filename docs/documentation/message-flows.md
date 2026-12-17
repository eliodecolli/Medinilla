---
title: Message Flows
description: Step-by-step sequences for each direction.
sidebar_position: 10
---

# Message Flows

## Connection setup

| # | Component | Action |
| --- | --- | --- |
| 1 | `GatewayEndpointExtensions.MapOcppWebSocketGateway` | Accepts `GET /ws/{clientIdentifier}`, validates WebSocket and identifier, runs `IChargerAuthenticator`, and negotiates a subprotocol from `GatewayOptions.Protocols` |
| 2 | `ChargerSocket.Consume` | Creates `ChargerSession(ChargerId, ConnectionId, Protocol, ConnectedAtUnixMs)` |
| 3 | `ConnectionRegistry.Register` | Registers the socket for the charger before telling Core (last registration wins) |
| 4 | `ChargerSocket.Consume` | Calls `IChargerIngress.ConnectAsync(session)` |
| 5 | `RedisChargerIngress.ConnectAsync` | Publishes `QueuedMessageRequest` with `Comms.MessageType = ClientConnect` and `RoutingKey = IInstanceIdentifier.RoutingKey` to the ingress channel |
| 6 | `ChargerSocket.Consume` | Enters the receive loop, forwarding each frame with `IChargerIngress.FrameAsync(session, frame)` |

On the core side, `RedisIngressWorker` → `CoreMessageDispatcher` → `OcppCallRouter.HandleConnectAsync` observes the charger location. A created or replaced location clears calls held by other connections (`"Connection replaced"`) and signals ready; a refresh signals ready; a stale connection is ignored.

## Charger-initiated call

```
charger ──[2,"req-1","BootNotification",{}]──► ChargerSocket
                                                 │ IChargerIngress.FrameAsync
                                                 ▼
                    RPUSH medinilla.core.request  (QueuedMessageRequest)
                      ClientIdentifier = charger
                      RoutingKey       = medinilla.ws.a1b2c3d4.response
                      Payload.MessageType = OcppFrame
                      Payload.ConnectionIdentifier = <socket guid>
                                                 │ BLPOP over ingress + ready (queue order alternates)
                                                 ▼
                                    RedisIngressWorker
                                      Task.Run -> CoreMessageDispatcher.DispatchAsync
                                        keyed IOcppCallRouter.HandleFrameAsync
                                          Observe location; TryActivateInboundAsync
                                          action executes -> reply bytes
                                                 │
                                    ChargerTransport.SendAsync
                    RPUSH medinilla.ws.a1b2c3d4.response  (QueuedMessageResponse)
                      Payload.MessageType = OcppFrame
                      Payload.ConnectionIdentifier = <socket guid>
                                                 │ BLPOP
                                                 ▼
                                    RedisDeliveryWorker -> RedisDeliveryReader
                                      IChargerConnections.SendAsync(charger, connId, frame)
                                                 │
                                    ConnectionRegistry -> ChargerSocket.WriteAsync
                                                 │
charger ◄─[3,"req-1",{}]─────────────────────────┘
```

The reply address comes from `QueuedMessageRequest.RoutingKey` (carried on `IngressFrame`), and the owning socket is selected by `ConnectionIdentifier`. A duplicate inbound CALL while the inbound active key is held gets an OCPP `CALLERROR` (`GenericError`, `"Duplicate inbound CALL."`).

## CSMS-initiated call

```
gRPC command (e.g. SetVariables / GetVariables, MedinillaGrpc)
        │
        ▼
keyed IOcppCallRouter (ocpp2.0.1) -> OcppCallRouter.SubmitCallAsync
   IChargerLocationStore.GetAsync(chargerId) ── null -> ChargerNotConnectedException
   ICommandExecutionService.RegisterExecution(chargerId, messageId, action)
   IOcppCallSequencer.EnqueueOutboundAsync
     RPUSH medinilla.ocpp.out.{chargerId}  (QueuedOutboundCall)
     RPUSH medinilla.ocpp.ready            (chargerId)
        │
        ▼
RedisIngressWorker -> CoreMessageDispatcher -> ChargerReadyMessage
   OcppCallRouter.DispatchReadyAsync(chargerId)
     locationStore.GetAsync(chargerId)
     sequencer.TryClaimNextOutboundAsync:
       SET medinilla.ocpp.active.out.{chargerId} claim:<guid>|connId NX PX 100s
       LPOP out queue -> swap claim for msgId|connId
     BaseOcppRoutingTable.Add(messageId, action)
     ChargerTransport.SendAsync
        │
        ▼
RPUSH medinilla.ws.a1b2c3d4.response  (QueuedMessageResponse, OcppFrame CALL)
        │
        ▼
RedisDeliveryWorker -> RedisDeliveryReader ──► ConnectionRegistry ──► ChargerSocket.WriteAsync
        │
charger ◄─[2,"out-1","GetVariables",{}]
        │
charger ──[3,"out-1",{}]──► ChargerSocket -> ingress -> medinilla.core.request (OcppFrame)
        │
        ▼
CoreMessageDispatcher -> OcppCallRouter.HandleFrameAsync
   HandleOutboundReplyAsync:
     active outbound must match messageId and connectionId
     DispatchCommandReplyAsync:
       BaseOcppRoutingTable.TryGetValue(messageId) -> resolve command
       BaseOcppRoutingTable.Remove(messageId)
       CALLRESULT: IOcppChargerCommand.HandleResponse -> ExecutionOutcome
       CALLERROR: no command lookup
       ICommandExecutionService.SetExecutionResult(chargerId, ExecutionResult{...})
   finally: sequencer.ReleaseAsync(outbound):
     clear active key; signal ready if outbound queue has more
```

`SubmitCallAsync` opens the audit row; the router closes it when the reply arrives, using the command's `ExecutionOutcome` for a CALLRESULT. See [Command audit](#command-audit) below.

## Offline charger

| # | Component | Action |
| --- | --- | --- |
| 1 | `OcppCallRouter.SubmitCallAsync` | `IChargerLocationStore.GetAsync` returns `null` |
| 2 | `OcppCallRouter.SubmitCallAsync` | Throws `ChargerNotConnectedException`; no audit row is opened and nothing is enqueued or sent |
| 3 | `MedinillaGrpc` | Returns `Error` carrying an OCPP `CALLERROR` (`GenericError`, `NotConnected:` prefix) |

A failure after the audit row is opened closes the row with `Error = true` and `ErrorMessage = "Error contacting charging station"`: an enqueue failure in `SubmitCallAsync` sets the result and rethrows; a send failure in `DispatchReadyAsync` sets the result, removes the routing entry and releases the outbound active key.

## Command audit

Every CSMS → charger call is audited via `ICommandExecutionService`, keyed by `MessageId`.

| Phase | Component | Call | Row state |
| --- | --- | --- | --- |
| Dispatch | `OcppCallRouter.SubmitCallAsync` | `RegisterExecution(chargerId, messageId, action)` | `Completed = false`, `Error = false` |
| Enqueue failure | `OcppCallRouter.SubmitCallAsync` (`catch` arm) | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
| Send failure | `OcppCallRouter.DispatchReadyAsync` (`catch` arm) | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
| Disconnect | `OcppCallRouter.HandleDisconnectAsync` → `ClearCallsAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
| Replaced | `OcppCallRouter.HandleConnectAsync` → `ClearCallsAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Connection replaced"})` | `Completed = true`, `Error = true` |
| Timeout | `OcppCallTimeoutSweeper.SweepAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Timed out"})` | `Completed = true`, `Error = true` |
| Reply (success) | `DispatchCommandReplyAsync`, from `HandleResponse`'s outcome | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=false, ErrorMessage=<status info or null>})` | `Completed = true`, `Error = false` |
| Reply (failed / partial) | `DispatchCommandReplyAsync`, from `HandleResponse`'s outcome | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage=<status info or failed-item lines>})` | `Completed = true`, `Error = true` |
| Reply (deserialize fail) | `DispatchCommandReplyAsync`, from `ExecutionOutcome.Unreadable` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Incoming charger response could not be serialized."})` | `Completed = true`, `Error = true` |
| Reply (no command registered) | `DispatchCommandReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Action <action> is not implemented on our end."})` | `Completed = true`, `Error = true` |
| Reply (command throws) | `DispatchCommandReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error while handling charger response."})` | `Completed = true`, `Error = true` |
| OCPP error | `DispatchCommandReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage=error.ErrorDescription})` | `Completed = true`, `Error = true` |

Rules for the `ExecutionOutcome` a command returns (`Failed` becomes `Error`, `Info` becomes `ErrorMessage`):

- `Error = false` only when every status is accepted — `Accepted` for the single-status commands and `GetVariables`, or `Accepted`/`RebootRequired` for `SetVariables`. Any other status sets `Error = true` and contributes to `ErrorMessage`: one `[Component.Instance.Variable: Status]` line each for `SetVariables`/`GetVariables`, or the status text (`Status (ReasonCode: AdditionalInfo)` when `StatusInfo` is present) for the single-status commands. On success the single-status commands still store that status text as `ErrorMessage`; `SetVariables`/`GetVariables` store `null`. Unknown statuses are real problems from a CSMS perspective — asking the charger for something it does not know about is a configuration / support issue worth surfacing.
- A CALLERROR always sets `Error = true`; `ErrorMessage` is the OCPP error description. Commands don't handle CALLERRORs.

## Concurrent requests in one direction

| # | Event | Result |
| --- | --- | --- |
| 1 | Charger sends inbound `req-1` | Inbound active key acquired; action runs |
| 2 | Charger sends inbound `req-2` while `req-1` is active | Rejected with `CALLERROR` (`GenericError`, `"Duplicate inbound CALL."`) |
| 3 | CSMS submits outbound `out-1` | Stored in `medinilla.ocpp.out.{chargerId}`; ready signaled |
| 4 | CSMS submits outbound `out-2` | Stored behind `out-1` in the charger's FIFO |
| 5 | Ready dispatch runs | `out-1` claimed as active outbound and sent |
| 6 | Charger replies to `out-1` | Active key cleared; queue has `out-2`, so ready is signaled again |
| 7 | Next ready dispatch runs | `out-2` claimed and sent |

Inbound and outbound lanes are independent, so a charger request and a CSMS request can be in flight at the same time. The in-process transport mirrors the same active-key and FIFO semantics in memory.

## Disconnect

| # | Component | Action |
| --- | --- | --- |
| 1 | `ChargerSocket` | Receive loop exits on close status or cancellation |
| 2 | `ChargerSocket.EndAsync` | `ConnectionRegistry.Remove(chargerId, connectionId)` removes only if this connection still owns the entry |
| 3 | `ChargerSocket.EndAsync` | `IChargerIngress.DisconnectAsync(session)` publishes `ClientDisconnect`; failures are logged |
| 4 | `ChargerSocket.DisposeAsync` | Closes and disposes the socket |
| 5 | `OcppCallRouter.HandleDisconnectAsync` | Releases active calls matching the connection id; failed outbound calls are audited and their routing entries removed |
| 6 | `OcppCallRouter.HandleDisconnectAsync` | `IChargerLocationStore.TryRemoveAsync` removes the location only if it still belongs to this connection; un-boots the charger when no live location remains |

If the process dies without disposing, the charger location key expires after 5 minutes (`OcppSequencing.LocationTtl`), and active call keys and `routing:out:{messageId}` entries expire after 100 seconds (`OcppSequencing.ActiveKeyTtl`, `RedisRoutingTable`).
