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
| 5 | `RedisChargerIngress.ConnectAsync` | Registers `ChargerRoute(IInstanceIdentifier.RoutingKey, session.ConnectionId, session.Protocol)` through `IChargerRouteTable.RegisterAsync`, writing `medinilla.ocpp.route.{chargerId}` as `routingKey\|connectionId\|protocol` with a 90-second TTL, and calls `GatewayRouteKeeper.Track`. No `ClientConnect` message is published. In-process, `InProcessChargerIngress` registers `ChargerRoute(InProcessTransport.RoutingKey, session.ConnectionId, session.Protocol)` in `InMemoryChargerRouteTable` |
| 6 | `ChargerSocket.Consume` | For an authenticated connection with a credential version, rechecks `IChargerCredentialSource` immediately and then every 5 minutes; a newer version, revoked record or removed charger closes the socket |
| 7 | `ChargerSocket.Consume` | Starts the sweep loop: a `PeriodicTimer` for `queue.SweepInterval` calls `Apply(session, queue.Sweep())` (disabled when the interval is not positive) |
| 8 | `ChargerSocket.Consume` | Enters the receive loop, passing each frame through `queue.FromCharger(frame)` and applying the returned actions: `ToCore` frames through `IChargerIngress.FrameAsync`, `ToCharger` frames written to the socket |

On the core side no connect message arrives: Core ignores legacy `ClientConnect` (logged at debug) and reads the route key when addressing an outbound call or reply. `GatewayRouteKeeper` refreshes each tracked route every 30 seconds (`OcppSequencing.RouteRefreshInterval`); Core keeps no lane state. Each socket owns its queue.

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
gRPC command (MedinillaGrpc)
  SetVariables / GetVariables / GetBaseReport
        │ keyed IOcppCallRouter (ocpp2.0.1)
  RequestStartTransaction / RequestStopTransaction / Reset
        │ IChargerCommandService
        │   IChargerRouteTable.GetAsync(chargerId) ── null -> ChargerNotConnectedException
        │   keyed IChargerOperations for route.Protocol ── none -> OcppProtocolNotSupportedException
        │   (start issues the token after resolving operations)
        ▼
keyed IOcppCallRouter (route protocol) -> SubmitCallAsync
   route protocol != router profile -> record failed command, OcppProtocolNotSupportedException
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
RedisWorkQueueWorker -> CoreMessageDispatcher -> keyed IOcppCallRouter.HandleFrameAsync
   OcppCallRouter.HandleOutboundReplyAsync:
     BaseOcppRoutingTable.TryGetValue(messageId) -> resolve command; missing -> log and return
     BaseOcppRoutingTable.Remove(messageId)
     CALLRESULT: IOcppChargerCommand.HandleResponse -> ExecutionOutcome
     CALLERROR: no command lookup
     ICommandExecutionService.SetExecutionResult(chargerId, ExecutionResult{...})
```

`SubmitCallAsync` sends directly through `IChargerTransport` and opens the audit row; there is no outbound work-queue envelope. Before sending it refuses a route whose protocol differs from the router profile, records the command as failed and throws `OcppProtocolNotSupportedException`. Queued outbound CALLs stay in the socket's queue in gateway memory. The router closes the audit row when the reply arrives, using the command's `ExecutionOutcome` for a CALLRESULT. If the routing-table add or the transport send fails, `SubmitCallAsync` records `"Error contacting charging station"`, removes any routing entry and rethrows. See [Command audit](#command-audit) below.

## Offline charger

| # | Component | Action |
| --- | --- | --- |
| 1 | `MedinillaGrpc` → `IChargerCommandService` (start, stop, reset) or keyed `IOcppCallRouter` (2.0.1 variables, base report) | `IChargerRouteTable.GetAsync` returns `null` |
| 2 | `ChargerCommandService.ResolveOperationsAsync` or `OcppCallRouter.SubmitCallAsync` | Throws `ChargerNotConnectedException`; no start token is issued, no audit row is opened and nothing is sent |
| 3 | `MedinillaGrpc` | Returns `Error` carrying an OCPP `CALLERROR` (`GenericError`, `NotConnected:` prefix) |

A failure after the audit row is opened closes the row with `Error = true` and `ErrorMessage = "Error contacting charging station"`: a routing-table add or transport send failure in `SubmitCallAsync` sets the result, removes the routing entry and rethrows. A call that was sent and is later timed out or cut off by a disconnect is closed by the socket's synthetic CALLERROR described below.

## Command audit

Every CSMS → charger call is audited via `ICommandExecutionService`, keyed by `MessageId`.

| Phase | Component | Call | Row state |
| --- | --- | --- | --- |
| Dispatch | `OcppCallRouter.SubmitCallAsync` | `RegisterExecution(chargerId, messageId, action)` | `Completed = false`, `Error = false` |
| Send/routing failure | `OcppCallRouter.SubmitCallAsync` (`catch` arm on routing-table add or transport send) | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
| Timeout | Socket's `OcppJMessageQueue.Sweep` returns synthetic CALLERROR `GenericError` / `"Timed out"` → `ChargerSocket` applies `ToCore` → Core `HandleFrameAsync` → `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Timed out"})` | `Completed = true`, `Error = true` |
| Disconnect | `ChargerSocket.EndAsync` applies `queue.Close()` returning synthetic CALLERROR `GenericError` / `"Error contacting charging station"` → Core `HandleFrameAsync` → `HandleOutboundReplyAsync` | `SetExecutionResult(chargerId, ExecutionResult{MessageId, ActionName, Error=true, ErrorMessage="Error contacting charging station"})` | `Completed = true`, `Error = true` |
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
| 1 | Charger sends inbound `req-1` | Socket's queue takes the inbound lane via `FromCharger` and returns the CALL in `ToCore`; socket forwards it to Core and the action runs |
| 2 | Charger sends inbound `req-2` while `req-1` is in flight | Queue buffers it in the per-socket inbound FIFO; if the queue is full it returns `CALLERROR` (`GenericError`, `"Inbound queue full."`) in `ToCharger` for the socket to write and drops the frame |
| 3 | Core replies to `req-1` | Socket feeds the reply to `FromCore`; queue clears the inbound lane, returns the reply in `ToCharger`, and hands the lane to `req-2` returning it in `ToCore` in the same locked step |
| 4 | Core handles `req-2` | Action runs after `req-1` |
| 5 | CSMS submits outbound `out-1` | `SubmitCallAsync` registers audit and routing entry and sends through the delivery list; the socket's `FromCore` takes the outbound lane and returns `out-1` in `ToCharger` |
| 6 | CSMS submits outbound `out-2` while `out-1` is in flight | Delivered to the socket; `FromCore` sees the outbound lane busy, so it is queued in the per-socket outbound FIFO (no length limit) |
| 7 | Charger replies to `out-1` | Socket feeds the reply to `FromCharger`; queue clears the outbound lane, returns the reply in `ToCore` and hands the lane to `out-2` returning it in `ToCharger` for the socket to write |
| 8 | Core handles the reply to `out-1` | Routing-table lookup, command response handling, audit result |

Inbound and outbound lanes are independent, so a charger request and a CSMS request can be in flight at the same time. Each socket's queue owns both lanes in gateway memory in `Medinilla.Sequencing`; the same rules apply in WebApi and Monolith. Core has no lanes and no queues for calls. Unmatched replies in either direction are logged and dropped by the queue. A call whose lane stays busy longer than `CallTimeout` is cleared by the socket's sweep timer calling `queue.Sweep()`.

## Disconnect

| # | Component | Action |
| --- | --- | --- |
| 1 | `ChargerSocket` | Receive loop exits on close status or cancellation |
| 2 | `ChargerSocket.EndAsync` | `ConnectionRegistry.Remove(chargerId, connectionId)` removes only if this connection still owns the entry |
| 3 | `ChargerSocket.EndAsync` | Applies `queue.Close()` before sending the disconnect to Core. `Close` returns synthetic CALLERROR `GenericError` / `"Error contacting charging station"` in `ToCore` for the in-flight and every queued outbound CALL and drops inbound CALLs. The socket forwards `ToCore` through the ingress; `RedisChargerIngress` publishes them to the work queue, `InProcessChargerIngress` calls the router directly |
| 4 | `ChargerSocket.EndAsync` | Calls `IChargerIngress.DisconnectAsync(session)`. `RedisChargerIngress` untracks the route in `GatewayRouteKeeper`, calls `IChargerRouteTable.UnregisterAsync` (best effort; non-cancellation failures are logged), and always publishes `ClientDisconnect`. `InProcessChargerIngress` unregisters the route and calls the router directly |
| 5 | Core `OcppCallRouter.HandleDisconnectAsync` | Does nothing. The charger keeps its `RegistrationStatus`, so it can reconnect without a new `BootNotification` |
| 6 | Core `OcppCallRouter.HandleFrameAsync` for each synthetic CALLERROR | Routes the reply through the normal reply path: routing-table lookup and removal, audit row closed with the error description (`"Error contacting charging station"`). Replies never write the route table |
| 7 | `ChargerSocket.DisposeAsync` | Stops the sweep loop, awaits `EndAsync`, closes and disposes the socket |

Queued inbound CALLs were dropped by the socket's queue; the charger will retry them after reconnecting.

If the process dies without disposing, the charger's route key `medinilla.ocpp.route.{chargerId}` expires after 90 seconds (`OcppSequencing.RouteTtl`) because `GatewayRouteKeeper` stops refreshing it, and `routing:out:{messageId}` entries expire after 1 hour (`OcppSequencing.RoutingEntryTtl`). Per-socket queue state is in memory and dies with the gateway process.
