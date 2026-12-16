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
| Outside components | `Medinilla.Gateway`, `Medinilla.Transport.Redis`, `Medinilla.Transport.InProcess`, `Medinilla.Transport.Webhooks`, `Medinilla.Adapters.Grpc`, hosts (`Medinilla.Core.WebApi`, `Medinilla.Core.Service`, `Medinilla.Webhooks.Service`, `Medinilla.Monolith`) | No |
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
| B5 | `Medinilla.Core.Service` | `Medinilla.Transport.Redis` state stores | Redis keys `medinilla.ocpp.location.{chargerId}`, `medinilla.ocpp.active.*`, `medinilla.ocpp.out.{chargerId}`, `routing:out:{messageId}` | `ChargerConnection`, `ActiveCall`, `QueuedOutboundCall`, action strings | Good |
| B6 | `Medinilla.Core.Ocpp201` app service | `Medinilla.Core.Ocpp201` app service (callee) | in-process | public `I*Service` interfaces | Good — in-layer call, DB models allowed |
| B7 | `Medinilla.Core.Ocpp201` | `Medinilla.Core.Abstractions` | in-process | OCPP envelope types and `RpcResult` | Good — no DB model |
| B8 | `Medinilla.Adapters.Grpc` (composed by `Medinilla.Core.Service`) | `Medinilla.Core.Ocpp201` | direct project reference | `MedinillaMapping` (`Mapping/query/ChargerMapping.cs`) consumes read models only | Good — no EF entity in the mapper |
| B9 | `Medinilla.Webhooks.Service` | webhook subscriber | HTTP POST, `application/protobuf` | `MedinillaHttpEvent` protobuf bytes (sent verbatim) | Good |

## Processes

| Process | Instances | Role |
| --- | --- | --- |
| `Medinilla.Core.WebApi` | Many | Publishes socket traffic to one shared ingress list; consumes its own per-instance delivery list |
| `Medinilla.Core.Service` | One or more | Consumes ingress plus the ready queue; publishes to per-instance delivery lists, the webhook event stream and Redis state |
| `Medinilla.Webhooks.Service` | One or more | Consumes the event stream as a consumer group; delivers webhooks over HTTP |
| `Medinilla.Monolith` | One | Gateway, core, webhooks and gRPC in one process with the in-process transport; no Redis |

## Queues

All queues are Redis lists. `RPUSH` writes; the ingress, ready and delivery queues are read with `BLPOP`, while each charger's outbound FIFO is written with `RPUSH` and dequeued with `LPOP` (and requeued at the front with `LPUSH` if a claim swap loses).

| Queue / key | Direction | Carries | Named by |
| --- | --- | --- | --- |
| `medinilla.core.request` | WebApi → CSMS | `QueuedMessageRequest` | `RedisTransportOptions.IngressChannel` (`Comms:RequestQueue` / `RequestQueue`) |
| `medinilla.ws.{instanceId}.response` | CSMS → WebApi | `QueuedMessageResponse` | `IInstanceIdentifier.RoutingKey` |
| `medinilla.ocpp.ready` | Core internal | charger id (ready signal) | `RedisOcppKeys.ReadyQueue` |
| `medinilla.ocpp.out.{chargerId}` | Core internal | `QueuedOutboundCall` | `RedisOcppKeys.OutboundQueue(chargerId)` |

One ingress list exists for the whole deployment. One delivery list exists per running WebApi process.

## Routing and state

Redis keys, not lists.

| Key | Value | TTL |
| --- | --- | --- |
| `medinilla.ocpp.location.{chargerId}` | `routingKey\|connectionId\|connectedAtUnixMs` | 5 minutes (`OcppSequencing.LocationTtl`) |
| `medinilla.ocpp.active.in.{chargerId}` | `messageId\|connectionId` | 100 seconds (`OcppSequencing.ActiveKeyTtl`) |
| `medinilla.ocpp.active.out.{chargerId}` | `messageId\|connectionId` (briefly `claim:{guid}\|connectionId` while claiming) | 100 seconds (`OcppSequencing.ActiveKeyTtl`) |
| `routing:out:{messageId}` | action name | 100 seconds (`RedisRoutingTable`) |

The CSMS reads the location key to address CSMS-initiated calls and the outbound routing key to map a reply message ID to its command action. Charger-initiated traffic carries its reply address on the envelope.

## Diagram

```
                    ┌───────────────────────────────────┐
   charger ──WS──►  │ WebApi (instance a1b2c3d4)        │
                    │  ChargerSocket / ConnectionRegistry│
                    │  RedisDeliveryWorker              │
                    └───┬──────────────────────────▲────┘
                        │                          │
        medinilla.core.request      medinilla.ws.a1b2c3d4.response
         (QueuedMessageRequest)      (QueuedMessageResponse)
                        │                          │
                    ┌───▼──────────────────────────┴────┐
                    │ Core.Service (CSMS)               │
                    │  RedisIngressWorker               │
                    │  CoreMessageDispatcher            │
                    │  OcppCallRouter / OcppCallSequencer│
                    └──────────────┬────────────────────┘
                                   │
                     medinilla.ocpp.location.{chargerId}
                     medinilla.ocpp.active.in.{chargerId} / active.out.{chargerId}
                     routing:out.{messageId}
```

## Reply addressing

| Origin | How the reply address is resolved |
| --- | --- |
| Charger-initiated | `QueuedMessageRequest.RoutingKey` (carried as `IngressFrame.RoutingKey`), plus `ConnectionIdentifier` to match the owning socket |
| CSMS-initiated | `IChargerLocationStore.GetAsync(chargerId)` returns the current `ChargerConnection` (`RoutingKey`, `ConnectionId`) |

A missing location on the CSMS-initiated path (`OcppCallRouter.SubmitCallAsync`) throws `ChargerNotConnectedException`. Deliveries whose connection id does not match the live socket are dropped by `ConnectionRegistry.SendAsync`.
