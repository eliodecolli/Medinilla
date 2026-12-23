---
title: Components
description: Components, entry points, dependency rules and host compositions.
sidebar_position: 2
---

# Components

Libraries live under `src/Core/`, thin hosts under `src/Services/`, and tests under `src/Tests/`. Components plug together through DI; each host is just a list of `Add…()` and `Map…()` calls plus bootstrap code.

## Components

| Component (`src/Core/...`) | What it is | Public entry points |
| --- | --- | --- |
| `Medinilla.Core.Abstractions` | Kernel: ports (`IOcppCallRouter`, `OcppProtocols`, `Sequencing/*` route table, routing table, transport and constants, `Transport/IChargerIngress`, `IChargerConnections`, `IOcppMessageQueue`/`OcppQueueActions`, `ChargerSession`, `Events/IChargerEventPublisher`, `IChargerEventFeed`), OCPP-J framing (`WAMP/`, `Tokenizer/`, parser/writer, `OcppPayloadSerializer`), event protos (`Protos/events`) | `AddOcppJson()` |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 business logic. Actions in `Actions/`, commands in `Commands/`, stateless call router in `v1/`, data access in `DataAccess/`, DTOs in `DataTypes/`, EF migrations in `DataAccess/Migrations` | `AddOcpp201(o => o.ConnectionString = …)` |
| `Medinilla.Gateway` | WebSocket gateway: `ChargerSocket` (owns one `IOcppMessageQueue` and does all socket I/O), `ConnectionRegistry : IChargerConnections`, minimal-API endpoint `/ws/{clientIdentifier}`, `GatewayOptions.Protocols`, `IChargerAuthenticator` (allow-all default) | `AddOcppWebSocketGateway(o?)`, `MapOcppWebSocketGateway()` |
| `Medinilla.Sequencing` | Per-socket OCPP-J call sequencing at the gateway. `OcppJMessageQueue : IOcppMessageQueue` holds in-memory inbound and outbound lanes per socket with FIFOs, hand-over, inbound queue limit and timeouts; it returns `OcppQueueActions` (frames for Core, frames for the charger) and performs no I/O. `ChargerSocket` drives it, including the sweep timer. Registers a transient `IOcppMessageQueue` | `AddOcppJSequencing(o?)` |
| `Medinilla.Transport.Redis` | Redis transport. `RedisTransportOptions { Uri, WorkQueue, Events { Stream, PayloadField, ConsumerGroup, ConsumerName } }`. Roles: `Gateway/` (`RedisChargerIngress`, `GatewayRouteKeeper`, `InstanceIdentifier`, `RedisDeliveryReader` + worker), `Core/` (`CoreMessageDispatcher`, `RedisCoreMessageSource`, `ChargerTransport`, `RedisRoutingTable`, `RedisChargerRouteTable`, work-queue worker), `Events/` (`RedisChargerEventPublisher`, `RedisChargerEventFeed`). `Messaging/` holds the old RealTime primitives (their namespace is still `Medinilla.RealTime`). Wire protos in `Protos/comms` (C# namespace `Medinilla.Transport.Redis.Comms`) | `AddRedisTransport(o).ForGateway()/.ForCore()/.ForEventPublisher()/.ForEventConsumer()`, `AddRedisWorkQueueWorker()`, `AddRedisDeliveryWorker()` |
| `Medinilla.Transport.InProcess` | One process, one replica, in-memory state, no Redis. `InProcessChargerIngress` calls the keyed `IOcppCallRouter` directly; `InProcessChargerTransport` sends through `IChargerConnections`; `InMemoryChargerRouteTable` and `InMemoryRoutingTable` keep state in memory; no work queue. | `AddInProcessTransport()` |
| `Medinilla.Transport.Webhooks` | Webhook delivery: `WebhookDeliveryProcessor`, dispatcher, signer, subscriptions; reads `IChargerEventFeed`, knows nothing about Redis | `AddWebhooks(o => …)`, `AddWebhookDeliveryWorker()` |
| `Medinilla.Adapters.Grpc` | gRPC services `MedinillaGrpc` and `MedinillaQueryGrpc` (in `Services/`) and the gRPC-to-OCPP/query mappings (`Mapping/ocpp`, `Mapping/query`) | `AddGrpcAdapter()`, `MapGrpcAdapter()` |
| `Medinilla.Adapters.Grpc.Contracts` | gRPC protos; C# namespaces `Medinilla.Adapters.Grpc.Contracts[.Service/.Query]` | none |

Hosts (`src/Services/`): each has a `HostComposition.Configure(services, configuration)` with all registrations; `Program.cs` holds only bootstrap, middleware and `Map…()`.

- `Medinilla.Core.WebApi` — gateway host, port 5033 HTTP/1. Gateway + `ForGateway()` + delivery worker + sequencing. Config `Comms:RequestQueue`, `Ocpp:Sequencing`, optional `Redis:Uri`.
- `Medinilla.Core.Service` — core host, gRPC on 5005 HTTP/2. `AddOcpp201` + `ForCore().ForEventPublisher()` + gRPC adapter + work-queue worker. No sequencing: it has no sockets. Config `ConnectionStrings:MedinillaCore`, `RequestQueue` (embedded `settings.json`), `Webhooks:EventsStream`, `Webhooks:PayloadField`, optional `Redis:Uri`.
- `Medinilla.Webhooks.Service` — worker host. Webhooks + `ForEventConsumer()` + delivery worker. Config `Webhooks:*` including `RedisUri`, `EventsStream`, `PayloadField`, `ConsumerGroup`, `ConsumerName`, `Secrets`, `Subscriptions`.
- `Medinilla.Monolith` — one replica, no Redis; WebSocket on 5033, gRPC on 5005. Ocpp201 + Gateway + Webhooks + gRPC + InProcess transport + webhook worker + sequencing. Config `ConnectionStrings:MedinillaCore`, `Ocpp:Sequencing`, `Webhooks` section.

## Dependency rules

```
Core.Abstractions  ◄── everything
Core.Ocpp201       ◄── Adapters.Grpc
Gateway            ◄── Core.Abstractions only
Sequencing         ◄── Core.Abstractions only
Transports         ◄── Core.Abstractions only
Webhooks           ◄── Core.Abstractions only
Adapters.Grpc      ◄── Core.Ocpp201 + Core.Abstractions + Adapters.Grpc.Contracts
Hosts              ◄── whatever they compose
```

- `Medinilla.Core.Abstractions` references no other project.
- `Medinilla.Core.Ocpp201` and the transports (`Transport.Redis`, `Transport.InProcess`, `Transport.Webhooks`) reference only `Medinilla.Core.Abstractions`.
- `Medinilla.Sequencing` references only `Medinilla.Core.Abstractions`.
- `Medinilla.Adapters.Grpc` references `Medinilla.Core.Ocpp201`, `Medinilla.Core.Abstractions` and `Medinilla.Adapters.Grpc.Contracts`.
- `Medinilla.Gateway` references only `Medinilla.Core.Abstractions`.
- Transports, Gateway, Sequencing and Webhooks never reference a core or each other.

## Background work

Components usually register their services through `Add…()` and export an opt-in `Add…Worker()` extension; only the host calls it. This keeps registration side-effect free so a loop a host did not ask for can never pop messages, and lets each host decide concurrency, timing, and which replica runs a worker. `AddOcppJSequencing()` registers only the transient `IOcppMessageQueue`; each `ChargerSocket` runs its own sweep timer against its queue.

| Worker entry point | Component | Unit of work it drives |
| --- | --- | --- |
| `ForGateway()` (registers `GatewayRouteKeeper` as hosted service) | `Transport.Redis` | `GatewayRouteKeeper.RefreshTrackedRoutesAsync` every `OcppSequencing.RouteRefreshInterval` (30 seconds) |
| `AddRedisWorkQueueWorker()` | `Transport.Redis` | `ICoreMessageSource.ReceiveAsync` → `CoreMessageDispatcher.DispatchAsync` |
| `AddRedisDeliveryWorker()` | `Transport.Redis` | `RedisDeliveryReader.ReadOnceAsync` → `IChargerConnections.SendAsync` |
| `AddWebhookDeliveryWorker()` | `Transport.Webhooks` | `IChargerEventFeed.ReadAsync` → `WebhookDeliveryProcessor.ProcessAsync` |

The in-process transport starts no worker. `InProcessChargerIngress` calls the keyed `IOcppCallRouter` directly; in the monolith each `ChargerSocket` owns its queue and sweep timer.

Endpoints are different: they are driven by incoming traffic, so the component owns them through `Map…()`.

## Host compositions

### Gateway host (`src/Services/Medinilla.Core.WebApi/HostComposition.cs`)

```csharp
public static void Configure(IServiceCollection services, IConfiguration configuration)
{
    services.AddOcppWebSocketGateway();
    services.AddRedisTransport(o =>
    {
        o.Uri = configuration["Redis:Uri"] ?? o.Uri;
        o.WorkQueue = configuration["Comms:RequestQueue"] ?? o.WorkQueue;
    }).ForGateway();
    services.AddRedisDeliveryWorker();
    services.AddOcppJSequencing();
}
```

### Core host (`src/Services/Medinilla.Core.Service/HostComposition.cs`)

```csharp
public static void Configure(IServiceCollection services, IConfiguration configuration)
{
    services.AddOcpp201(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
    services.AddRedisTransport(o =>
    {
        o.Uri = configuration["Redis:Uri"] ?? o.Uri;
        o.WorkQueue = configuration["RequestQueue"] ?? o.WorkQueue;
        o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
        o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
    }).ForCore().ForEventPublisher();
    services.AddGrpcAdapter();
    services.AddRedisWorkQueueWorker();
}
```

### Webhooks host (`src/Services/Medinilla.Webhooks.Service/HostComposition.cs`)

```csharp
public static void Configure(IServiceCollection services, IConfiguration configuration)
{
    services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
    services.AddRedisTransport(o =>
    {
        o.Uri = configuration["Webhooks:RedisUri"] ?? o.Uri;
        o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
        o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
        o.Events.ConsumerGroup = configuration["Webhooks:ConsumerGroup"] ?? o.Events.ConsumerGroup;
        o.Events.ConsumerName = configuration["Webhooks:ConsumerName"];
    }).ForEventConsumer();
    services.AddWebhookDeliveryWorker();
}
```

### Monolith host (`src/Services/Medinilla.Monolith/HostComposition.cs`)

```csharp
public static void Configure(IServiceCollection services, IConfiguration configuration)
{
    services.AddOcpp201(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
    services.AddOcppWebSocketGateway();
    services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
    services.AddGrpcAdapter();
    services.AddInProcessTransport();
    services.AddWebhookDeliveryWorker();
    services.AddOcppJSequencing();
}
```

## InProcess or Redis

Use `Medinilla.Transport.InProcess` for one replica running in a single process with all state in memory and no Redis (the monolith). Use `Medinilla.Transport.Redis` when there are several replicas or separate hosts, so charger routes, routing and events live on Redis. In both cases `AddOcppJSequencing()` registers the transient `IOcppMessageQueue`, and each `ChargerSocket` owns one queue and keeps its sequencing lanes in memory.

The in-process transport has no work queue and no work-queue worker. `InProcessChargerIngress` calls the keyed `IOcppCallRouter` directly and `InProcessChargerTransport` calls `IChargerConnections` directly. `InMemoryChargerRouteTable` and `InMemoryRoutingTable` hold route and routing entries in memory; routing entries expire after `OcppSequencing.RoutingEntryTtl` (1 hour). Each socket's queue has its own sweep timer started by `ChargerSocket`.

## Composition tests

Each host's registrations are protected by the composition tests in `src/Tests/Medinilla.Services.Tests` (`GatewayCompositionShould`, `CoreCompositionShould`, `WebhooksCompositionShould`, `MonolithCompositionShould`).
