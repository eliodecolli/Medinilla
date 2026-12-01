---
title: Architecture
description: Processes, queues and the naming scheme used between WebApi and CSMS.
sidebar_position: 2
---

# Architecture

## Service boundaries

Every value that leaves the service layer is an explicit contract (DTO), mapped inside the
service that owns the data. DB models may travel freely **inside** the service layer,
including between services, but must never reach an outside component.

### Layer map

| Layer | Assemblies / folders | May see DB models? |
| --- | --- | --- |
| Service layer (owns data) | `Medinilla.DataAccess`, `Medillina.Core` (`v1/Services`, `Actions`, `Commands`, `Events`) | Yes |
| Outside components | `Medinilla.Core.Service/Communication` (`MedinillaGrpc`, `MedinillaQueryGrpc`, `InterfaceCommunication`, `Mapping`), `Medinilla.Core.WebApi`, `Medinilla.Webhooks.Service`, `Medinilla.RealTime` | No |
| Transport contracts | `Medinilla.Core.gRPC` protos, `Medinilla.Core.SharedContracts` protos | n/a |

Read models produced for outside components live in `Medillina.Core/Contracts/`. Transport
adapters perform exactly one hop (`DTO → proto` or `proto → DTO`).

### Boundary inventory

| # | Owning service | Outside component | Transport | Contract | Status |
| --- | --- | --- | --- | --- | --- |
| B1 | `Medinilla.Core.WebApi` | charger (OCPP CS) | WebSocket, `ocpp2.0.1` | `OcppCallRequest` / `OcppCallResult` / `OcppCallError` | Good — no DB model |
| B2 | `Medinilla.Core.WebApi` ↔ `Medinilla.Core.Service` | peer process | Redis lists `medinilla.core.request`, `medinilla.ws.{instance}.response` | `QueuedMessageRequest`, `QueuedMessageResponse`, `Comms`, `CommsMessageType` | Good — contract-first |
| B3 | `Medinilla.Core.Service` (gRPC adapter) | gRPC consumers | gRPC `OcppService` + `QueryService` | `Medinilla.Core.gRPC` protos; app-service calls return `ChargerReadModel` / `ConnectorReadModel` | Good — no DB model |
| B4 | `Medinilla.Core.Service` | `Medinilla.Webhooks.Service` | Redis stream `Webhooks:EventsStream` | `MedinillaHttpEvent` + event payload protos | Good — reference pattern |
| B5 | `Medinilla.Core.Service` | `Medinilla.RealTime` routing table | Redis string keys `medinilla.ws.routing.{clientId}` | `IWebSocketRoutingTable` — strings only | Good |
| B6 | `Medillina.Core` app service | `Medillina.Core` app service (callee) | in-process | public `I*Service` interfaces | Good — in-layer call, DB models allowed |
| B7 | `Medillina.Core` | `Medinilla.Infrastructure` | in-process | OCPP envelope types and `RpcResult` | Good — no DB model |
| B8 | `Medinilla.Core.Service` | `Medinilla.DataAccess` | transitive via `Medillina.Core` | `ChargerMapping` consumes read models only | Good — no EF entity in the mapper |
| B9 | `Medinilla.Webhooks.Service` | webhook subscriber | HTTP POST, JSON | protobuf event → JSON | Good |

## Processes

| Process | Instances | Queue role |
| --- | --- | --- |
| `Medinilla.Core.WebApi` | Many | Publishes to one shared request queue; consumes its own response queue |
| `Medinilla.Core.Service` | One or more | Consumes the shared request queue; publishes to per-instance response queues |

## Queues

All queues are Redis lists. `RPUSH` writes, `BLPOP` reads.

| Queue | Direction | Carries | Named by |
| --- | --- | --- | --- |
| `medinilla.core.request` | WebApi → CSMS | `QueuedMessageRequest` | `Comms:RequestQueue` config |
| `medinilla.ws.{instanceId}.response` | CSMS → WebApi | `QueuedMessageResponse` | `IInstanceIdentifier.ResponseQueue` |

One request queue exists for the whole deployment. One response queue exists per running WebApi process.

## Routing table

Redis string keys, not lists.

| Key | Value | TTL |
| --- | --- | --- |
| `medinilla.ws.routing.{clientId}` | Response queue name of the owning WebApi instance | 60s |

The CSMS reads this table to address CSMS-initiated calls. Charger-initiated traffic does not use it — the reply address travels on the envelope.

## Diagram

```
                    ┌──────────────────────────────┐
   charger ──WS──►  │ WebApi (instance a1b2c3d4)   │
                    │  WebSocketDigestionService   │
                    └───┬──────────────────────▲───┘
                        │                      │
        medinilla.core.request      medinilla.ws.a1b2c3d4.response
         (QueuedMessageRequest)      (QueuedMessageResponse)
                        │                      │
                    ┌───▼──────────────────────┴───┐
                    │ Core.Service (CSMS)          │
                    │  CoreInterfaceCommunication  │
                    │  OcppRequestDispatcher       │
                    └──────────────┬───────────────┘
                                   │
                       medinilla.ws.routing.{clientId}
                          (clientId → response queue)
```

## Reply addressing

| Origin | How the reply address is resolved |
| --- | --- |
| Charger-initiated | `QueuedMessageRequest.ResponseQueue` on the inbound envelope |
| CSMS-initiated | `IWebSocketRoutingTable.GetResponseQueueAsync(clientId)` |

A routing-table miss on the CSMS-initiated path throws `ChargerNotConnectedException`.
