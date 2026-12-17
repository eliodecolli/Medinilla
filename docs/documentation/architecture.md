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
| B5 | `Medinilla.Core.Service` | `Medinilla.Transport.Redis` state stores | Redis keys `medinilla.ocpp.location.{chargerId}`, `routing:out:{messageId}` | `ChargerConnection`, action strings | Good |
| B6 | `Medinilla.Core.Ocpp201` app service | `Medinilla.Core.Ocpp201` app service (callee) | in-process | public `I*Service` interfaces | Good — in-layer call, DB models allowed |
| B7 | `Medinilla.Core.Ocpp201` | `Medinilla.Core.Abstractions` | in-process | OCPP envelope types and `RpcResult` | Good — no DB model |
| B8 | `Medinilla.Adapters.Grpc` (composed by `Medinilla.Core.Service`) | `Medinilla.Core.Ocpp201` | direct project reference | `MedinillaMapping` (`Mapping/query/ChargerMapping.cs`) consumes read models only | Good — no EF entity in the mapper |
| B9 | `Medinilla.Webhooks.Service` | webhook subscriber | HTTP POST, `application/protobuf` | `MedinillaHttpEvent` protobuf bytes (sent verbatim) | Good |

## Processes

| Process | Instances | Role |
| --- | --- | --- |
| `Medinilla.Core.WebApi` | Many | Decorates gateway ingress and connections with per-connection sequencing; publishes socket traffic to one shared work queue; consumes its own per-instance delivery list |
| `Medinilla.Core.Service` | One or more | Consumes the work queue; handles OCPP statelessly; publishes to per-instance delivery lists, the webhook event stream and Redis state |
| `Medinilla.Webhooks.Service` | One or more | Consumes the event stream as a consumer group; delivers webhooks over HTTP |
| `Medinilla.Monolith` | One | Gateway, sequencing, core, webhooks and gRPC in one process with the in-process transport; no Redis |

## Queues

All queues are Redis lists. `RPUSH` writes; the work queue and delivery queues are read with `BLPOP`.
The work queue is the renamed ingress queue; the list name `medinilla.core.request` is unchanged.
Per-connection call queues live in gateway memory, in `Medinilla.Sequencing`, not in Redis.

| Queue / key | Direction | Carries | Named by |
| --- | --- | --- | --- |
| `medinilla.core.request` | WebApi → CSMS | `QueuedMessageRequest` | `RedisTransportOptions.WorkQueue` (`Comms:RequestQueue` / `RequestQueue`) |
| `medinilla.ws.{instanceId}.response` | CSMS → WebApi | `QueuedMessageResponse` | `IInstanceIdentifier.RoutingKey` |

One work queue exists for the whole deployment. One delivery list exists per running WebApi process.

## Routing and state

Redis keys, not lists. Per-connection sequencing lanes are in gateway memory.

| Key | Value | TTL |
| --- | --- | --- |
| `medinilla.ocpp.location.{chargerId}` | `routingKey\|connectionId\|connectedAtUnixMs` | 5 minutes (`OcppSequencing.LocationTtl`) |
| `routing:out:{messageId}` | action name | 1 hour (`OcppSequencing.RoutingEntryTtl`) |

The CSMS reads the location key to address CSMS-initiated calls and to route replies; inbound
replies fall back to the envelope's routing key only when the location key has no entry. The router
records the location on connect and inbound CALL frames only; replies, including the gateway's
synthetic CALLERRORs, never touch the location store. The outbound routing key maps a reply
message ID to its command action and is only a safety net for leaked entries. Charger-initiated
traffic carries its fallback reply address on the envelope.

## Diagram

```
                    ┌────────────────────────────────────┐
   charger ──WS──►  │ WebApi (instance a1b2c3d4)         │
                    │  ChargerSocket / ConnectionRegistry│
                    │  Sequencing (per-connection lanes) │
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
                     medinilla.ocpp.location.{chargerId}
                     routing:out.{messageId}
```

## Reply addressing

| Origin | How the reply address is resolved |
| --- | --- |
| Charger-initiated | `IChargerLocationStore.GetAsync(chargerId)` returns the current `ChargerConnection`; only when the store has no entry, fall back to `QueuedMessageRequest.RoutingKey` (carried as `IngressFrame.RoutingKey`) plus `ConnectionIdentifier` to match the owning socket |
| CSMS-initiated | `IChargerLocationStore.GetAsync(chargerId)` returns the current `ChargerConnection` (`RoutingKey`, `ConnectionId`) |

A missing location on the submit path (`OcppCallRouter.SubmitCallAsync`) throws `ChargerNotConnectedException`. A submit that fails while adding the routing entry or sending the frame records `"Error contacting charging station"` and rethrows. An outbound call that times out or is cut off by a disconnect reaches Core as a synthetic CALLERROR with `"Timed out"` or `"Error contacting charging station"` and fails the audit row through the normal reply path. Deliveries whose connection id does not match the live socket are dropped by `ConnectionRegistry.SendAsync`.
