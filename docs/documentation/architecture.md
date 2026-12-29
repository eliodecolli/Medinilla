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
| Kernel | `Medinilla.Core` (`DataAccess/`, `Services/`, `Authorization/`, `Events/`, `Routing/`) | Yes |
| Protocol modules | `Medinilla.Core.Ocpp201` (`Actions/`, `Commands/`, `DataTypes/`, `DataAccess/`, `v1/Services`) | Yes |
| Persistence | `Medinilla.Persistence` (`Migrations/`, design-time factory) | Yes |
| Outside components | `Medinilla.Gateway`, `Medinilla.Sequencing`, `Medinilla.Transport.Redis`, `Medinilla.Transport.InProcess`, `Medinilla.Transport.Webhooks`, `Medinilla.Adapters.Grpc`, hosts (`Medinilla.Core.WebApi`, `Medinilla.Core.Service`, `Medinilla.Webhooks.Service`, `Medinilla.Monolith`) | No |
| Transport contracts | `Medinilla.Adapters.Grpc.Contracts` protos, `Medinilla.Transport.Redis` `Protos/comms` protos | n/a |

Read models produced for outside components live in `Medinilla.Core/Services/` (`ChargerReadModel`,
`ConnectorReadModel`). Transport adapters perform exactly one hop (`DTO → proto` or `proto → DTO`).

## Kernel and modules

`Medinilla.Core` is the protocol-free kernel. It owns the domain model and `MedinillaOcppDbContext`
(`DataAccess/Relational/`), authorization, charger boot/status/heartbeat/id-token/tariff/command-audit/query
services (`Services/`, `Authorization/`), application events and mappers (`Events/`), and the shared
`OcppCallRouter` and protocol contracts (`Routing/`).

`Medinilla.Core.Abstractions` holds the OCPP-J framing, transport and routing contracts, and webhook
protos; it references no other project.

Protocol modules match the project name pattern `Medinilla.Core.Ocpp*`. Each module owns its protocol's
DTOs, actions, commands, entity models and module services, and registers a protocol profile.

| Project | Owns | References |
| --- | --- | --- |
| `Medinilla.Core.Abstractions` | OCPP-J framing, transport and routing contracts, webhook protos | none |
| `Medinilla.Core` | Domain model, `MedinillaOcppDbContext`, shared services, events, call router | Abstractions |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 DTOs, actions, commands, module models and services | Core, Abstractions |
| `Medinilla.Core.Ocpp16` | OCPP 1.6 DTOs, actions and profile | Core, Abstractions |
| `Medinilla.Persistence` | Migrations and design-time factory | Core and every module |
| `Medinilla.Adapters.Grpc` | gRPC services and mappings | Core, every module, Adapters.Grpc.Contracts, Abstractions |

Gateway, sequencing and transports reference `Medinilla.Core.Abstractions` only and never reference a
protocol module. Protocol modules never reference one another. The architecture test in
`src/Tests/Medinilla.Services.Tests/ArchitectureShould.cs` checks the `.csproj` project references for
these rules and discovers modules by the `Medinilla.Core.Ocpp*` name pattern.

Models are contributed to the single `MedinillaOcppDbContext` in the kernel through
`IEntityModelContributor`, so one migration history in `Medinilla.Persistence` sees every table.

### Keyed protocol registration

`AddMedinillaCore(options)` registers the shared kernel services once, including `AddOcppJson()`. Each
module registers its protocol through `AddOcppProtocol(profile)`: `AddOcpp201()` registers an
`OcppProtocolProfile` for `OcppProtocols.Ocpp201` (`"ocpp2.0.1"`) and `AddOcpp16()` registers one for
`OcppProtocols.Ocpp16` (`"ocpp1.6"`).

The profile, `IOcppCallRouter`, `IOcppActionsFactory`, `IOcppChargerCommandFactory`, every `IOcppAction`
and every `IOcppChargerCommand` are keyed services under the protocol name. No unkeyed registration of
those types remains, so two protocols cannot collide on an action or command name. The profile carries the
wire differences (`IOcppErrorVocabulary.FormatViolation`, `IOcppErrorVocabulary.OccurrenceConstraintViolation`,
and `ReplyToUnknownMessageType`).

The kernel also registers `IChargerCommandService`, which reads the charger's live route and resolves the
keyed `IChargerOperations` for `route.Protocol`. `AddOcpp201()` registers `ChargerOperations` under
`ocpp2.0.1`; `AddOcpp16()` registers no operations yet, so start, stop and reset for a 1.6 charger return a
not-supported error naming the protocol. The gateway chooses the subprotocol from `GatewayOptions.Protocols`
(default 2.0.1, then 1.6); no common subprotocol closes the connection before a session exists.

### Boundary inventory

| # | Owning service | Outside component | Transport | Contract | Status |
| --- | --- | --- | --- | --- | --- |
| B1 | `Medinilla.Gateway` | charger (OCPP CS) | WebSocket, negotiated `ocpp2.0.1` or `ocpp1.6` (from `GatewayOptions.Protocols`) | `OcppCallRequest` / `OcppCallResult` / `OcppCallError` | Good — no DB model |
| B2 | `Medinilla.Core.WebApi` ↔ `Medinilla.Core.Service` | peer process | Redis lists `medinilla.core.request`, `medinilla.ws.{instanceId}.response` | `QueuedMessageRequest`, `QueuedMessageResponse`, `Comms`, `CommsMessageType` | Good — contract-first |
| B3 | `Medinilla.Core.Service` (hosting `Medinilla.Adapters.Grpc`) | gRPC consumers | gRPC `OcppService` + `QueryService` + `ProvisioningService` | `Medinilla.Adapters.Grpc.Contracts` protos; query calls return `ChargerReadModel` / `ConnectorReadModel` | Good — no DB model; gRPC has no authentication and returns passwords, keep it private |
| B4 | `Medinilla.Core.Service` | `Medinilla.Webhooks.Service` | Redis stream (default `medinilla:{webhooks}:events`, key `Webhooks:EventsStream`) | `MedinillaHttpEvent` + event payload protos | Good — reference pattern |
| B5 | `Medinilla.Gateway` / `Medinilla.Core.Service` | `Medinilla.Transport.Redis` state stores | Redis keys `medinilla.ocpp.route.{chargerId}`, `routing:out:{messageId}`, `medinilla.ocpp.credential.{chargerId}`, pub/sub `medinilla.ocpp.credential.disconnect` | `ChargerRoute`, action strings, credential record protobuf, disconnect message | Good — hashes only, never plain passwords |
| B6 | Kernel or module app service | Kernel or module app service (callee) | in-process | public `I*Service` interfaces | Good — in-layer call, DB models allowed |
| B7 | Protocol module | `Medinilla.Core.Abstractions` | in-process | OCPP envelope types and `RpcResult` | Good — no DB model |
| B8 | `Medinilla.Adapters.Grpc` (composed by `Medinilla.Core.Service`) | `Medinilla.Core` and the protocol modules | direct project reference | `MedinillaMapping` (`Mapping/query/ChargerMapping.cs`) consumes read models from `Medinilla.Core.Services` only | Good — no EF entity in the mapper |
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
| `medinilla.ocpp.route.{chargerId}` | `routingKey\|connectionId\|protocol` | 90 seconds (`OcppSequencing.RouteTtl`), refreshed every 30 seconds (`OcppSequencing.RouteRefreshInterval`) by the owning gateway |
| `routing:out:{messageId}` | action name | 1 hour (`OcppSequencing.RoutingEntryTtl`) |

The gateway owns the route key: it registers the route (including the negotiated protocol) unconditionally on connect, refreshes tracked
routes every 30 seconds (`GatewayRouteKeeper`; extend only if the value is still ours, re-create only
if missing), and unregisters on disconnect (delete only if the value is still ours, best effort). Values
that do not parse as three non-empty parts count as no route. The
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
| CSMS-initiated | `IChargerRouteTable.GetAsync(chargerId)` returns the current `ChargerRoute` (`RoutingKey`, `ConnectionId`, `Protocol`) |

A missing route on the submit path (`OcppCallRouter.SubmitCallAsync`) throws `ChargerNotConnectedException`. A submit that fails while adding the routing entry or sending the frame records `"Error contacting charging station"` and rethrows. An outbound call that times out or is cut off by a disconnect reaches Core as a synthetic CALLERROR with `"Timed out"` or `"Error contacting charging station"` and fails the audit row through the normal reply path. `OcppCallRouter.HandleDisconnectAsync` does nothing: disconnect leaves the stored registration status unchanged, and `connected` comes from the route table. Deliveries whose connection id does not match the live socket are dropped by `ConnectionRegistry.SendAsync`.
