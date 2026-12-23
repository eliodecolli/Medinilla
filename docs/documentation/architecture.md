---
title: Architecture
description: Processes, queues and the naming scheme used between WebApi and CSMS.
sidebar_position: 3
---

# Architecture

## Service boundaries

Every value that leaves the service layer is an explicit contract (DTO), mapped inside the
service that owns the data. DB models may travel freely **inside** the service layer,
including between services, but must never reach an outside component.

### Layer map

| Layer | Assemblies / folders | May see DB models? |
| --- | --- | --- |
| Service layer (owns data) | `Medinilla.Core.Ocpp201` (`DataAccess/`, `DataTypes/`, `v1/Services`, `Actions`, `Commands`, `Events`) | Yes |
| Outside components | `Medinilla.Gateway`, `Medinilla.Sequencing`, `Medinilla.Transport.Redis`, `Medinilla.Transport.InProcess`, `Medinilla.Transport.Webhooks`, `Medinilla.Adapters.Grpc`, hosts (`Medinilla.Core.WebApi`, `Medinilla.Core.Service`, `Medinilla.Webhooks.Service`, `Medinilla.Monolith`) | No |
| Transport contracts | `Medinilla.Adapters.Grpc.Contracts` protos, `Medinilla.Transport.Redis` `Protos/comms` protos | n/a |

Read models produced for outside components live in `Medinilla.Core.Ocpp201/Contracts/`. Transport
adapters perform exactly one hop (`DTO → proto` or `proto → DTO`).

### Boundary inventory

| # | Owning service | Outside component | Transport | Contract | Status |
| --- | --- | --- | --- | --- | --- |
| B1 | `Medinilla.Gateway` | charger (OCPP CS) | WebSocket, `ocpp2.0.1` (from `GatewayOptions.Protocols`) | `OcppCallRequest` / `OcppCallResult` / `OcppCallError` | Good — no DB model |
| B2 | `Medinilla.Core.WebApi` ↔ `Medinilla.Core.Service` | peer process | Redis lists `medinilla.core.request`, `medinilla.ws.{instanceId}.response` | `QueuedMessageRequest`, `QueuedMessageResponse`, `Comms`, `CommsMessageType` | Good — contract-first |
| B3 | `Medinilla.Core.Service` (hosting `Medinilla.Adapters.Grpc`) | gRPC consumers | gRPC `OcppService` + `QueryService` | `Medinilla.Adapters.Grpc.Contracts` protos; query calls return `ChargerReadModel` / `ConnectorReadModel` | Good — no DB model |
| B4 | `Medinilla.Core.Service` | `Medinilla.Webhooks.Service` | Redis stream (default `medinilla:{webhooks}:events`, key `Webhooks:EventsStream`) | `MedinillaHttpEvent` + event payload protos | Good — reference pattern |
| B5 | `Medinilla.Gateway` / `Medinilla.Core.Service` | `Medinilla.Transport.Redis` state stores | Redis keys `medinilla.ocpp.route.{chargerId}`, `routing:out:{messageId}` | `ChargerRoute`, action strings | Good |
| B6 | `Medinilla.Core.Ocpp201` app service | `Medinilla.Core.Ocpp201` app service (callee) | in-process | public `I*Service` interfaces | Good — in-layer call, DB models allowed |
| B7 | `Medinilla.Core.Ocpp201` | `Medinilla.Core.Abstractions` | in-process | OCPP envelope types and `RpcResult` | Good — no DB model |
| B8 | `Medinilla.Adapters.Grpc` (composed by `Medinilla.Core.Service`) | `Medinilla.Core.Ocpp201` | direct project reference | `MedinillaMapping` (`Mapping/query/ChargerMapping.cs`) consumes read models only | Good — no EF entity in the mapper |
| B9 | `Medinilla.Webhooks.Service` | webhook subscriber | HTTP POST, `application/protobuf` | `MedinillaHttpEvent` protobuf bytes (sent verbatim) | Good |

## Processes

| Process | Instances | Role |
| --- | --- | --- |
| `Medinilla.Core.WebApi` | Many | Each `ChargerSocket` owns one sequencing queue; publishes socket traffic to one shared work queue; writes and refreshes charger routes; consumes its own per-instance delivery list |
| `Medinilla.Core.Service` | One or more | Consumes the work queue; handles OCPP statelessly; reads charger routes; publishes to per-instance delivery lists, the webhook event stream and Redis routing state |
| `Medinilla.Webhooks.Service` | One or more | Consumes the event stream as a consumer group; delivers webhooks over HTTP |
| `Medinilla.Monolith` | One | Gateway, per-socket sequencing, core, webhooks and gRPC in one process with the in-process transport; no Redis |

## Queues

All queues are Redis lists. `RPUSH` writes; the work queue and delivery queues are read with `BLPOP`.
The work queue is the renamed ingress queue; the list name `medinilla.core.request` is unchanged.
Per-socket call queues live in gateway memory, one per `ChargerSocket` in `Medinilla.Sequencing`, not in Redis.

| Queue / key | Direction | Carries | Named by |
| --- | --- | --- | --- |
| `medinilla.core.request` | WebApi → CSMS | `QueuedMessageRequest` | `RedisTransportOptions.WorkQueue` (`Comms:RequestQueue` / `RequestQueue`) |
| `medinilla.ws.{instanceId}.response` | CSMS → WebApi | `QueuedMessageResponse` | `IInstanceIdentifier.RoutingKey` |

One work queue exists for the whole deployment. One delivery list exists per running WebApi process.

## Routing and state

Redis keys, not lists. Per-socket sequencing lanes are in gateway memory.

| Key | Value | TTL |
| --- | --- | --- |
| `medinilla.ocpp.route.{chargerId}` | `routingKey\|connectionId` | 90 seconds (`OcppSequencing.RouteTtl`), refreshed every 30 seconds (`OcppSequencing.RouteRefreshInterval`) by the owning gateway |
| `routing:out:{messageId}` | action name | 1 hour (`OcppSequencing.RoutingEntryTtl`) |

The gateway owns the route key: it registers the route unconditionally on connect, refreshes tracked
routes every 30 seconds (`GatewayRouteKeeper`; extend only if the value is still ours, re-create only
if missing), and unregisters on disconnect (delete only if the value is still ours, best effort). The
CSMS (Core) only reads the route key to address CSMS-initiated calls and to route replies to
charger-initiated calls; replies to charger-initiated CALLs fall back to the envelope's routing key
and connection id only when the route key has no entry. Replies never write the route key. The
outbound routing key maps a reply message ID to its command action and is only a safety net for
leaked entries. Charger-initiated traffic carries its fallback reply address on the envelope.

## Diagram

```
                    ┌────────────────────────────────────┐
   charger ──WS──►  │ WebApi (instance a1b2c3d4)         │
                    │  ChargerSocket (per-socket queue)  │
                    │  ConnectionRegistry                │
                    │  GatewayRouteKeeper                │
                    │  RedisDeliveryWorker               │
                    └───┬───────────────────────────▲─────┘
                        │                           │
        medinilla.core.request       medinilla.ws.a1b2c3d4.response
         (QueuedMessageRequest)       (QueuedMessageResponse)
                        │                           │
                    ┌───▼───────────────────────────┴─────┐
                    │ Core.Service (CSMS)                 │
                    │  RedisWorkQueueWorker               │
                    │  CoreMessageDispatcher              │
                    │  OcppCallRouter (stateless)         │
                    └──────────────┬──────────────────────┘
                                   │
                     medinilla.ocpp.route.{chargerId}
                     routing:out.{messageId}
```

## Reply addressing

| Origin | How the reply address is resolved |
| --- | --- |
| Charger-initiated | `IChargerRouteTable.GetAsync(chargerId)` returns the current `ChargerRoute`; only when the table has no entry, fall back to `QueuedMessageRequest.RoutingKey` (carried as `IngressFrame.RoutingKey`) plus `ConnectionIdentifier` to match the owning socket |
| CSMS-initiated | `IChargerRouteTable.GetAsync(chargerId)` returns the current `ChargerRoute` (`RoutingKey`, `ConnectionId`) |

A missing route on the submit path (`OcppCallRouter.SubmitCallAsync`) throws `ChargerNotConnectedException`. A submit that fails while adding the routing entry or sending the frame records `"Error contacting charging station"` and rethrows. An outbound call that times out or is cut off by a disconnect reaches Core as a synthetic CALLERROR with `"Timed out"` or `"Error contacting charging station"` and fails the audit row through the normal reply path. `OcppCallRouter.HandleDisconnectAsync` marks the charger offline only when the route is gone or still belongs to the disconnecting connection. Deliveries whose connection id does not match the live socket are dropped by `ConnectionRegistry.SendAsync`.
