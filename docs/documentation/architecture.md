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
| Kernel | `Medinilla.Core` (`DataAccess/`, `Services/`, `Authorization/`, `Events/`, `Routing/`, `Configuration/`) | Yes |
| Contracts | `Medinilla.Core.Abstractions` (`WAMP/`, `Transport/`, `Sequencing/`, `Events/`, `Security/`, `Interfaces/`, `Protos/events/`) | No |
| Protocol modules | `Medinilla.Core.Ocpp201` (`Actions/`, `Commands/`, `DataTypes/`, `DataAccess/`, `Interfaces/`, `v1/Services/`), `Medinilla.Core.Ocpp16` (`Actions/`, `Commands/`, `DataTypes/`, `DataAccess/`, `Services/`, `Interfaces/`, `Configuration/`) | Yes |
| Persistence | `Medinilla.Persistence` (`Migrations/`, design-time factory) | Yes |
| Outside components | `Medinilla.Gateway`, `Medinilla.Sequencing`, `Medinilla.Transport.Redis`, `Medinilla.Transport.InProcess`, `Medinilla.Transport.Webhooks`, `Medinilla.Adapters.Grpc`, `Medinilla.Logging`, hosts (`Medinilla.Core.WebApi`, `Medinilla.Core.Service`, `Medinilla.Webhooks.Service`, `Medinilla.Monolith`) | No |
| Transport contracts | `Medinilla.Adapters.Grpc.Contracts` protos, `Medinilla.Transport.Redis` `Protos/comms` protos | n/a |

Read models produced for outside components live in `Medinilla.Core/Services/` (`ChargerReadModel`,
`ConnectorReadModel`). Transport adapters perform exactly one hop (`DTO → proto` or `proto → DTO`).

## Kernel and modules

`Medinilla.Core` is the protocol-free kernel. It owns the domain model and `MedinillaOcppDbContext`
(`DataAccess/Relational/`), authorization algorithms (`Authorization/`), charger boot, status
notification, heartbeat, id-token, tariff, authorization, transaction, command-audit, query,
credential provisioning and credential rotation services (`Services/`), application events and mappers
(`Events/`), and the shared `OcppCallRouter` and protocol contracts (`Routing/`).

`Medinilla.Core.Abstractions` holds the OCPP-J framing, transport, routing, sequencing, event and
security/credential contracts, and webhook protos; it references no other project.

Protocol modules match the project name pattern `Medinilla.Core.Ocpp*`. Each module owns its protocol's
DTOs, actions, commands, entity models and module services, and registers a protocol profile.

| Project | Owns | References |
| --- | --- | --- |
| `Medinilla.Core.Abstractions` | OCPP-J framing, transport, routing and credential contracts, webhook protos | none |
| `Medinilla.Core` | Domain model, `MedinillaOcppDbContext`, shared services, events, call router | Abstractions |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 DTOs, actions, commands, module models and services | Core, Abstractions |
| `Medinilla.Core.Ocpp16` | OCPP 1.6 DTOs, actions, commands, configuration, module models and services | Core, Abstractions |
| `Medinilla.Persistence` | Migrations and design-time factory | Core and every module |
| `Medinilla.Adapters.Grpc` | gRPC services and mappings | Core, every module, Adapters.Grpc.Contracts, Abstractions |

Gateway, sequencing and transports reference `Medinilla.Core.Abstractions` only and never reference a
protocol module. Protocol modules never reference one another. The architecture test in
`src/Tests/Medinilla.Services.Tests/ArchitectureShould.cs` checks that `Medinilla.Core` and
`Medinilla.Core.Abstractions` do not reference a module, adapter, transport or host, that modules never
reference one another, and that the gateway and transports never reference a module; it discovers
modules by the `Medinilla.Core.Ocpp*` name pattern.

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
and `ReplyToUnknownMessageType`): OCPP 2.0.1 replies to an unknown message type with a CALLERROR and OCPP
1.6 ignores it, and each vocabulary keeps its protocol's error-code spelling.

The kernel also registers `IChargerCommandService`, which reads the charger's live route and resolves the
keyed `IChargerOperations` for `route.Protocol`; a missing route throws `ChargerNotConnectedException`,
and a protocol without keyed operations throws `OcppProtocolNotSupportedException` naming the protocol.
`AddOcpp201()` registers `ChargerOperations` under `ocpp2.0.1` (`RequestStartTransaction`,
`RequestStopTransaction`, `Reset`); `AddOcpp16()` registers `ChargerOperations` under `ocpp1.6`
(`RemoteStartTransaction`, `RemoteStopTransaction`, `Reset`).

`AddOcpp16()` also registers `IOcpp16ConfigurationOperations` and `IOcpp16ConfigurationStore` for gRPC
`Ocpp16Service`. That includes `RotateAuthorizationKey`, which stores a pending key on the credential
record and sends `ChangeConfiguration` for `AuthorizationKey`. Pending-key promotion and the
`KeyLoginReport` envelope on the work queue are described in
[Charger Authentication](./charger-authentication.md#key-rotation-ocpp-16).

The gateway chooses the subprotocol from `GatewayOptions.Protocols` (default 2.0.1, then 1.6); no common
subprotocol closes the connection before a session exists (see [Gateway](./gateway.md#subprotocol-choice)).

### Boundary inventory

| # | Owning service | Outside component | Transport | Contract | Status |
| --- | --- | --- | --- | --- | --- |
| B1 | `Medinilla.Gateway` | charger (OCPP CS) | WebSocket, negotiated `ocpp2.0.1` or `ocpp1.6` (from `GatewayOptions.Protocols`) | OCPP-J CALL / CALLRESULT / CALLERROR frames (parsed in Core as `OcppCallRequest` / `OcppCallResult` / `OcppCallError`) | Good — no DB model |
| B2 | `Medinilla.Core.WebApi` ↔ `Medinilla.Core.Service` | peer process | Redis lists `medinilla.core.request`, `medinilla.ws.{instanceId}.response` | `QueuedMessageRequest` (OCPP `Comms`, credential request, key login report), `QueuedMessageResponse` (OCPP `Comms`, credential reply), `CommsMessageType` | Good — contract-first |
| B3 | `Medinilla.Core.Service` (hosting `Medinilla.Adapters.Grpc`) | gRPC consumers | gRPC `OcppService` + `Ocpp16Service` + `QueryService` + `ProvisioningService` | `Medinilla.Adapters.Grpc.Contracts` protos; query calls return `ChargerReadModel` / `ConnectorReadModel` | Good — no DB model; gRPC has no authentication and returns passwords, keep it private |
| B4 | `Medinilla.Core.Service` | `Medinilla.Webhooks.Service` | Redis stream (default `medinilla:{webhooks}:events`, key `Webhooks:EventsStream`) | `MedinillaHttpEvent` + event payload protos | Good — reference pattern |
| B5 | `Medinilla.Gateway` / `Medinilla.Core.Service` | `Medinilla.Transport.Redis` state stores | Redis keys `medinilla.ocpp.route.{chargerId}`, `routing:out:{messageId}`, `medinilla.ocpp.credential.{chargerId}`, pub/sub `medinilla.ocpp.credential.disconnect` | `ChargerRoute`, action strings, `ChargerCredentialRecord` protobuf, `ChargerCredentialDisconnect` message | Good — credential cache holds hashes only, never plain passwords |
| B6 | Kernel or module app service | Kernel or module app service (callee) | in-process | public `I*Service` interfaces | Good — in-layer call, DB models allowed |
| B7 | Protocol module | `Medinilla.Core.Abstractions` | in-process | OCPP envelope types and `RpcResult` | Good — no DB model |
| B8 | `Medinilla.Adapters.Grpc` (composed by `Medinilla.Core.Service`) | `Medinilla.Core` and the protocol modules | direct project reference | `ChargerReadModel` / `ConnectorReadModel` for query calls; protocol DTOs for command mappings | Good — no EF entity in the mappers |
| B9 | `Medinilla.Webhooks.Service` | webhook subscriber | HTTP POST, `application/protobuf` | `MedinillaHttpEvent` protobuf bytes (sent verbatim) | Good |

## Processes

| Process | Instances | Role |
| --- | --- | --- |
| `Medinilla.Core.WebApi` | Many | Each `ChargerSocket` owns one sequencing queue; publishes socket traffic, credential requests and pending-key login reports to one shared work queue; writes and refreshes charger routes; subscribes to credential disconnect broadcasts; consumes its own per-instance delivery list |
| `Medinilla.Core.Service` | One or more | Consumes the work queue (OCPP frames, disconnects, credential requests, pending-key login reports); handles OCPP statelessly; serves gRPC; reads charger routes; writes outbound routing entries, credential cache entries and disconnect broadcasts; publishes to per-instance delivery lists and the webhook event stream |
| `Medinilla.Webhooks.Service` | One or more | Consumes the event stream as a consumer group; delivers webhooks over HTTP |
| `Medinilla.Monolith` | One | Gateway, per-socket sequencing, core, webhooks and gRPC in one process with the in-process transport; no Redis; password changes, revocations and key promotions close local sockets directly |

## Queues

The work and delivery queues are Redis lists. `RPUSH` writes; the work queue and delivery queues are read
with `BLPOP`. The webhook event stream is a Redis stream (B4). Per-socket call queues live in gateway
memory, one per `ChargerSocket` in `Medinilla.Sequencing`, not in Redis. See
[Contracts](./contracts.md#envelope-usage) for the envelope fields and [Redis Delivery](./redis-delivery.md)
for the gateway consumer.

| Queue / key | Direction | Carries | Named by |
| --- | --- | --- | --- |
| `medinilla.core.request` | WebApi → CSMS | `QueuedMessageRequest`: OCPP frames and `ClientDisconnect` (`Comms`), `ChargerCredentialRequest`, `ChargerKeyLoginReport` | `RedisTransportOptions.WorkQueue` (gateway `Comms:RequestQueue`; core `RequestQueue`) |
| `medinilla.ws.{instanceId}.response` | CSMS → WebApi | `QueuedMessageResponse`: OCPP frames (`Comms`), `ChargerCredentialReply` | `IInstanceIdentifier.RoutingKey` |

`RedisWorkQueueWorker` parses each envelope and `CoreMessageDispatcher` selects one scoped handler: `RedisCredentialRequestHandler`
for credential requests, `KeyLoginReportHandler` for pending-key login reports, otherwise
`OcppCommsHandler`, which dispatches `Comms.Payload` to the keyed `IOcppCallRouter` for `Comms.Protocol`
(see [CSMS Service](./csms-service.md)).

In the Redis deployment, one work queue exists for the whole deployment and one delivery list exists per
running WebApi process.

## Routing and state

Redis keys, not lists. Per-socket sequencing lanes are in gateway memory (see [Sequencing](./sequencing.md#options)).

| Key | Value | TTL |
| --- | --- | --- |
| `medinilla.ocpp.route.{chargerId}` | `routingKey\|connectionId\|protocol` | 90 seconds (`OcppSequencing.RouteTtl`), refreshed every 30 seconds (`OcppSequencing.RouteRefreshInterval`) by the owning gateway |
| `routing:out:{messageId}` | action name | 1 hour (`OcppSequencing.RoutingEntryTtl`) |
| `medinilla.ocpp.credential.{chargerId}` | Redis hash: `v` (version) and `r` (`ChargerCredentialRecord` protobuf, current and pending hashes) | `RedisTransportOptions.CredentialTtl` (default 10 minutes) |

Password changes, revocations and key promotions are broadcast on the pub/sub channel
`medinilla.ocpp.credential.disconnect` with `ChargerCredentialDisconnect`; see
[Charger Authentication](./charger-authentication.md#credential-lookup-and-the-redis-cache).

The gateway owns the route key: it registers the route (including the negotiated protocol)
unconditionally on connect, refreshes tracked routes every 30 seconds (`GatewayRouteKeeper`; extend
only if the value is still ours, re-create only if missing), and unregisters on disconnect (delete only
if the value is still ours, best effort). Values
that do not split at the last two `|` into three non-empty parts count as no route. Core reads the route
key for command dispatch, query read models, CSMS-initiated calls and replies to charger-initiated calls.
Replies to charger-initiated CALLs fall back to the envelope's routing key and connection id only when the
route key has no entry. Replies never write the route key. The outbound routing key
(`routing:out:{messageId}`) maps a reply message ID to its command action; its 1-hour TTL only cleans up
leaked entries. In the Redis transport, charger-initiated traffic carries its fallback reply address on
the envelope. See [Routing Table](./routing-table.md).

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
                     routing:out:{messageId}
                     medinilla.ocpp.credential.{chargerId}
```

## Reply addressing

| Origin | How the reply address is resolved |
| --- | --- |
| Charger-initiated | `IChargerRouteTable.GetAsync(chargerId)` returns the current `ChargerRoute`; only when the table has no entry, fall back to `QueuedMessageRequest.RoutingKey` (carried as `IngressFrame.RoutingKey`) plus `ConnectionIdentifier` to match the owning socket |
| CSMS-initiated | `IChargerRouteTable.GetAsync(chargerId)` returns the current `ChargerRoute` (`RoutingKey`, `ConnectionId`, `Protocol`) |

A missing route on the submit path (`OcppCallRouter.SubmitCallAsync`) or reachability check
(`EnsureReachableAsync`) throws `ChargerNotConnectedException`. A submit that fails while adding the
routing entry or sending the frame records `"Error contacting charging station"` and rethrows. A call
whose route protocol differs from the router profile records a failed audit row and throws
`OcppProtocolNotSupportedException` without adding a routing entry or sending. An outbound call that
times out or is cut off by a disconnect reaches Core as a synthetic CALLERROR with `"Timed out"` or
`"Error contacting charging station"` and fails the audit row through the normal reply path.
`OcppCallRouter.HandleDisconnectAsync` does nothing: disconnect leaves the stored registration status
unchanged, and `connected` comes from the route table. Deliveries whose connection id does not match the
live socket are dropped by `ConnectionRegistry.SendAsync`. See
[CSMS Service → Reply addressing](./csms-service.md#reply-addressing).
