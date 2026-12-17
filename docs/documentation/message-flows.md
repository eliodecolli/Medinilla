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
| 4 | `ChargerSocket.Consume` | Calls `IChargerIngress.ConnectAsync(session)`; in hosts this is `SequencingChargerIngress`, which creates per-connection state and forwards to the inner ingress |
| 5 | `RedisChargerIngress.ConnectAsync` | Publishes `QueuedMessageRequest` with `Comms.MessageType = ClientConnect` and `RoutingKey = IInstanceIdentifier.RoutingKey` to the work queue |
| 6 | `ChargerSocket.Consume` | Enters the receive loop, forwarding each frame with `IChargerIngress.FrameAsync(session, frame)`; the gateway sequencer applies the inbound lane rules |

On the core side, `RedisWorkQueueWorker` → `CoreMessageDispatcher` → keyed `IOcppCallRouter.HandleConnectAsync`. The router calls `IChargerLocationStore.ObserveAsync` with the refresh throttle bypassed. The location store records created, replaced or refreshed, and ignores a stale connection (an older `ConnectedAtUnixMs`). Core keeps no lane state. The sequencer's per-connection state was created before the connect frame was forwarded.

## Charger-initiated call

```
charger ──[2,"req-1","BootNotification",{}]──► ChargerSocket
                                                 │ IChargerIngress.FrameAsync
                                                 ▼
                              SequencingChargerIngress.FrameAsync
                                inbound CALL: lane free -> take it and forward
                                              busy -> queue, or queue full ->
                                                CALLERROR GenericError
                                                "Inbound queue full." to socket
                                                 │ inner ingress
                                                 ▼
                    RPUSH medinilla.core.request  (QueuedMessageRequest)
                      ClientIdentifier = charger
                      RoutingKey       = medinilla.ws.a1b2c3d4.response
                      Payload.MessageType = OcppFrame
                      Payload.ConnectionIdentifier = <socket guid>
                                                 │ BLPOP medinilla.core.request
                                                 ▼
                                    RedisWorkQueueWorker
                                      Task.Run -> CoreMessageDispatcher.DispatchAsync
                                        keyed IOcppCallRouter.HandleFrameAsync
                                          observe location from the CALL frame
                                          validate -> action executes -> reply bytes
                                                 │
                                    OcppCallRouter reply routing
                                      location store connection, else frame routing key + connId
                                    ChargerTransport.SendAsync
                    RPUSH medinilla.ws.a1b2c3d4.response  (QueuedMessageResponse)
                      Payload.MessageType = OcppFrame
                      Payload.ConnectionIdentifier = <socket guid>
                                                 │ BLPOP
                                                 ▼
                                    RedisDeliveryWorker -> RedisDeliveryReader
                                      IChargerConnections.SendAsync(charger, connId, frame)
                                                 │ SequencingChargerConnections.SendAsync
                                                 │   reply matches inbound id -> send to socket,
                                                 │   hand over next queued inbound CALL
                                                 ▼
                                    ConnectionRegistry -> ChargerSocket.WriteAsync
                                                 │
charger ◄─[3,"req-1",{}]─────────────────────────┘
```

If the inbound lane is busy, the sequencer holds the CALL in its per-connection FIFO. It accepts up to `InboundQueueLimit` queued CALLs (default 3, not counting the one in flight). When the queue is full it writes `CALLERROR` (`GenericError`, `"Inbound queue full."`) straight back to the socket through the inner `IChargerConnections` and drops the frame; it never reaches Core. When Core's reply to the in-flight CALL is sent, the sequencer clears the lane and hands it to the next queued CALL in the same locked step.

The reply is sent directly and never goes through the work queue. Its destination is the location store's current connection for the charger; only when the location store has no entry does it fall back to the frame's routing key and connection id. Core never updates the location store from replies.

## CSMS-initiated call

```
gRPC command (e.g. SetVariables / GetVariables, MedinillaGrpc)
        │
        ▼
keyed IOcppCallRouter (ocpp2.0.1) -> SubmitCallAsync
   IChargerLocationStore.GetAsync(chargerId) ── null -> ChargerNotConnectedException
   ICommandExecutionService.RegisterExecution(chargerId, messageId, action)
   BaseOcppRoutingTable.Add(messageId, action)   (TTL 1 hour)
   ChargerTransport.SendAsync
        │
        ▼
RPUSH medinilla.ws.a1b2c3d4.response  (QueuedMessageResponse, OcppFrame CALL)
        │
        ▼
RedisDeliveryWorker -> RedisDeliveryReader ──► IChargerConnections.SendAsync
        │                                        (SequencingChargerConnections)
        │  outbound CALL: lane free -> send to socket
        │                  busy -> queue and accept
        ▼
ConnectionRegistry ──► ChargerSocket.WriteAsync
        │
charger ◄─[2,"out-1","GetVariables",{}]
        │
charger ──[3,"out-1",{}]──► ChargerSocket -> IChargerIngress.FrameAsync
        │                                        (SequencingChargerIngress)
        │  CALLRESULT/CALLERROR matches outbound id:
        │    forward reply to inner ingress, hand over next queued outbound CALL
        │  no match: log and drop
        ▼
RedisChargerIngress publishes OcppFrame to medinilla.core.request
        │
        ▼
RedisWorkQueueWorker -> CoreMessageDispatcher -> keyed IOcppCallRouter.HandleFrameAsync
   (reply path does not touch the location store)
   OcppCallRouter.HandleOutboundReplyAsync:
     BaseOcppRoutingTable.TryGetValue(messageId) -> resolve command; missing -> log and return
     BaseOcppRoutingTable.Remove(messageId)
     CALLRESULT: IOcppChargerCommand.HandleResponse -> ExecutionOutcome
     CALLERROR: no command lookup
     ICommandExecutionService.SetExecutionResult(chargerId, ExecutionResult{...})
```

`SubmitCallAsync` sends directly through `IChargerTransport` and opens the audit row; there is no outbound work-queue envelope. Queued outbound CALLs stay in gateway memory. The router closes the audit row when the reply arrives, using the command's `ExecutionOutcome` for a CALLRESULT. If the routing-table add or the transport send fails, `SubmitCallAsync` records `"Error contacting charging station"`, removes any routing entry and rethrows. See [Command audit](#command-audit) below.

## Offline charger

| # | Component | Action |
| --- | --- | --- |
| 1 | `MedinillaGrpc` → keyed `IOcppCallRouter` → `OcppCallRouter.SubmitCallAsync` | `IChargerLocationStore.GetAsync` returns `null` |
| 2 | `OcppCallRouter.SubmitCallAsync` | Throws `ChargerNotConnectedException`; no audit row is opened and nothing is sent |
| 3 | `MedinillaGrpc` | Returns `Error` carrying an OCPP `CALLERROR` (`GenericError`, `NotConnected:` prefix) |

A failure after the audit row is opened closes the row with `Error = true` and `ErrorMessage = "Error contacting charging station"`: a routing-table add or transport send failure in `SubmitCallAsync` sets the result, removes the routing entry and rethrows. A call that was sent and is later timed out or cut off by a disconnect is closed by the gateway's synthetic CALLERROR described below.

## Command audit

Every CSMS → charger call is audited via `ICommandExecutionService`, keyed by `MessageId`.

| Phase | Component | Call | Row state |
| --- | --- | --- | --- |
| Dispatch | `OcppCallRouter.SubmitCallAsync` | `RegisterExecution(chargerId, messageId, action)` | `Completed = false`, `Error = false` |
| Send/routing failure | `OcppCallRouter.SubmitCallAsync` (`catch` arm on routing-table add or transport send) | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
| Timeout | Gateway `SequencingTimeoutSweeper` sends synthetic CALLERROR `GenericError` / `"Timed out"` → Core `HandleFrameAsync` → `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Timed out"})` | `Completed = true`, `Error = true` |
| Disconnect | Gateway `ConnectionSequencer.DisconnectAsync` sends synthetic CALLERROR `GenericError` / `"Error contacting charging station"` → Core `HandleFrameAsync` → `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
| Reply (success) | `HandleOutboundReplyAsync`, from `HandleResponse`'s outcome | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=false, ErrorMessage=<status info or null>})` | `Completed = true`, `Error = false` |
| Reply (failed / partial) | `HandleOutboundReplyAsync`, from `HandleResponse`'s outcome | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage=<status info or failed-item lines>})` | `Completed = true`, `Error = true` |
| Reply (deserialize fail) | `HandleOutboundReplyAsync`, from `ExecutionOutcome.Unreadable` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Incoming charger response could not be serialized."})` | `Completed = true`, `Error = true` |
| Reply (no command registered) | `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Action <action> is not implemented on our end."})` | `Completed = true`, `Error = true` |
| Reply (command throws) | `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error while handling charger response."})` | `Completed = true`, `Error = true` |
| OCPP error | `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage=error.ErrorDescription})` | `Completed = true`, `Error = true` |

Rules for the `ExecutionOutcome` a command returns (`Failed` becomes `Error`, `Info` becomes `ErrorMessage`):

- `Error = false` only when every status is accepted — `Accepted` for the single-status commands and `GetVariables`, or `Accepted`/`RebootRequired` for `SetVariables`. Any other status sets `Error = true` and contributes to `ErrorMessage`: one `[Component.Instance.Variable: Status]` line each for `SetVariables`/`GetVariables`, or the status text (`Status (ReasonCode: AdditionalInfo)` when `StatusInfo` is present) for the single-status commands. On success the single-status commands still store that status text as `ErrorMessage`; `SetVariables`/`GetVariables` store `null`. Unknown statuses are real problems from a CSMS perspective — asking the charger for something it does not know about is a configuration / support issue worth surfacing.
- A CALLERROR always sets `Error = true`; `ErrorMessage` is the OCPP error description. Commands don't handle CALLERRORs.

## Concurrent requests in one direction

| # | Event | Result |
| --- | --- | --- |
| 1 | Charger sends inbound `req-1` | Gateway takes the inbound lane; the CALL is forwarded to Core; action runs |
| 2 | Charger sends inbound `req-2` while `req-1` is in flight | Queued in the gateway's per-connection inbound FIFO; if the queue is full the charger gets `CALLERROR` (`GenericError`, `"Inbound queue full."`) and the frame is dropped |
| 3 | Core replies to `req-1` | Gateway clears the inbound lane, sends the reply to the socket and hands the lane to `req-2` in the same locked step, forwarding `req-2` to Core |
| 4 | Core handles `req-2` | Action runs after `req-1` |
| 5 | CSMS submits outbound `out-1` | `SubmitCallAsync` registers audit and routing entry and sends through the delivery list; gateway takes the outbound lane and sends `out-1` to the socket |
| 6 | CSMS submits outbound `out-2` while `out-1` is in flight | Delivered to the gateway; outbound lane busy, so it is queued in the per-connection outbound FIFO (no length limit) |
| 7 | Charger replies to `out-1` | Gateway clears the outbound lane, forwards the reply to Core and hands the lane to `out-2`, sending it to the socket |
| 8 | Core handles the reply to `out-1` | Routing-table lookup, command response handling, audit result |

Inbound and outbound lanes are independent, so a charger request and a CSMS request can be in flight at the same time. Both lanes live per connection in gateway memory in `Medinilla.Sequencing`; the same rules apply in WebApi and Monolith. Core has no lanes and no queues for calls. Unmatched replies in either direction are logged and dropped by the gateway. A call whose lane stays busy longer than `CallTimeout` is cleared by the gateway sweeper.

## Disconnect

| # | Component | Action |
| --- | --- | --- |
| 1 | `ChargerSocket` | Receive loop exits on close status or cancellation |
| 2 | `ChargerSocket.EndAsync` | `ConnectionRegistry.Remove(chargerId, connectionId)` removes only if this connection still owns the entry |
| 3 | `ChargerSocket.EndAsync` | Calls `IChargerIngress.DisconnectAsync(session)`; in hosts `SequencingChargerIngress` removes the connection state |
| 4 | `SequencingChargerIngress` | For the in-flight outbound CALL and every queued outbound CALL, forwards a synthetic CALLERROR `GenericError` / `"Error contacting charging station"` to the inner ingress; drops queued inbound CALLs; forwards the disconnect itself. Inner `RedisChargerIngress` publishes them to the work queue; `InProcessChargerIngress` calls the router directly. |
| 5 | `ChargerSocket.DisposeAsync` | Closes and disposes the socket |
| 6 | Core `OcppCallRouter.HandleDisconnectAsync` | `IChargerLocationStore.TryRemoveAsync` removes the location only if it still belongs to this connection; un-boots the charger when no live location remains |
| 7 | Core `OcppCallRouter.HandleFrameAsync` for each synthetic CALLERROR | Routes the reply through the normal reply path: routing-table lookup and removal, audit row closed with the error description (`"Error contacting charging station"`). Replies never touch the location store. |

Queued inbound CALLs were dropped by the gateway; the charger will retry them after reconnecting.

If the process dies without disposing, the charger location key expires after 5 minutes (`OcppSequencing.LocationTtl`) and `routing:out:{messageId}` entries expire after 1 hour (`OcppSequencing.RoutingEntryTtl`). Per-connection sequencing state is in memory and dies with the gateway process.
