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
| `Medinilla.Core.Abstractions` | Kernel: ports (`IOcppCallRouter`, `OcppProtocols`, `Sequencing/*` stores and queues, `Transport/IChargerIngress`, `IChargerConnections`, `ChargerSession`, `Events/IChargerEventPublisher`, `IChargerEventFeed`), OCPP-J framing (`WAMP/`, `Tokenizer/`, parser/writer, `OcppPayloadSerializer`), event protos (`Protos/events`) | `AddOcppJson()` |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 business logic. Actions in `Actions/`, commands in `Commands/`, router/sequencer in `v1/`, data access in `DataAccess/`, DTOs in `DataTypes/`, EF migrations in `DataAccess/Migrations` | `AddOcpp201(o => o.ConnectionString = …)`, `AddOcppCallTimeoutSweeperWorker()` |
| `Medinilla.Gateway` | WebSocket gateway: `ChargerSocket`, `ConnectionRegistry : IChargerConnections`, minimal-API endpoint `/ws/{clientIdentifier}`, `GatewayOptions.Protocols`, `IChargerAuthenticator` (allow-all default) | `AddOcppWebSocketGateway(o?)`, `MapOcppWebSocketGateway()` |
| `Medinilla.Transport.Redis` | Redis transport. `RedisTransportOptions { Uri, IngressChannel, Events { Stream, PayloadField, ConsumerGroup, ConsumerName } }`. Roles: `Gateway/` (`RedisChargerIngress`, `InstanceIdentifier`, `RedisDeliveryReader` + worker), `Core/` (`CoreMessageDispatcher`, `RedisCoreMessageSource`, `ChargerTransport`, `RedisRoutingTable`, Redis sequencing stores and ingress worker), `Events/` (`RedisChargerEventPublisher`, `RedisChargerEventFeed`). `Messaging/` holds the old RealTime primitives (their namespace is still `Medinilla.RealTime`). Wire protos in `Protos/comms` (C# namespace `Medinilla.Transport.Redis.Comms`) | `AddRedisTransport(o).ForGateway()/.ForCore()/.ForEventPublisher()/.ForEventConsumer()`, `AddRedisIngressWorker()`, `AddRedisDeliveryWorker()` |
| `Medinilla.Transport.InProcess` | One process, one replica, in-memory state, no Redis | `AddInProcessTransport()`, `AddInProcessReadyWorker()` |
| `Medinilla.Transport.Webhooks` | Webhook delivery: `WebhookDeliveryProcessor`, dispatcher, signer, subscriptions; reads `IChargerEventFeed`, knows nothing about Redis | `AddWebhooks(o => …)`, `AddWebhookDeliveryWorker()` |
| `Medinilla.Adapters.Grpc` | gRPC services `MedinillaGrpc` and `MedinillaQueryGrpc` (in `Services/`) and the gRPC-to-OCPP/query mappings (`Mapping/ocpp`, `Mapping/query`) | `AddGrpcAdapter()`, `MapGrpcAdapter()` |
| `Medinilla.Adapters.Grpc.Contracts` | gRPC protos; C# namespaces `Medinilla.Adapters.Grpc.Contracts[.Service/.Query]` | none |

Hosts (`src/Services/`): each has a `HostComposition.Configure(services, configuration)` with all registrations; `Program.cs` holds only bootstrap, middleware and `Map…()`.

- `Medinilla.Core.WebApi` — gateway host, port 5033 HTTP/1. Gateway + `ForGateway()` + delivery worker. Config `Comms:RequestQueue`, optional `Redis:Uri`.
- `Medinilla.Core.Service` — core host, gRPC on 5005 HTTP/2. `AddOcpp201` + `ForCore().ForEventPublisher()` + gRPC adapter + ingress and timeout-sweeper workers. Config `ConnectionStrings:MedinillaCore`, `RequestQueue` (embedded `settings.json`), `Webhooks:EventsStream`, `Webhooks:PayloadField`, optional `Redis:Uri`.
- `Medinilla.Webhooks.Service` — worker host. Webhooks + `ForEventConsumer()` + delivery worker. Config `Webhooks:*` including `RedisUri`, `EventsStream`, `PayloadField`, `ConsumerGroup`, `ConsumerName`, `Secrets`, `Subscriptions`.
- `Medinilla.Monolith` — one replica, no Redis; WebSocket on 5033, gRPC on 5005. Ocpp201 + Gateway + Webhooks + gRPC + InProcess transport + ready, timeout-sweeper and webhook workers. Config `ConnectionStrings:MedinillaCore`, `Webhooks` section.

## Dependency rules

```
Core.Abstractions  ◄── everything
Core.Ocpp201       ◄── Adapters.Grpc
Gateway            ◄── Core.Abstractions only
Transports         ◄── Core.Abstractions only
Webhooks           ◄── Core.Abstractions only
Adapters.Grpc      ◄── Core.Ocpp201 + Core.Abstractions + Adapters.Grpc.Contracts
Hosts              ◄── whatever they compose
```

- `Medinilla.Core.Abstractions` references no other project.
- `Medinilla.Core.Ocpp201` and the transports (`Transport.Redis`, `Transport.InProcess`, `Transport.Webhooks`) reference only `Medinilla.Core.Abstractions`.
- `Medinilla.Adapters.Grpc` references `Medinilla.Core.Ocpp201`, `Medinilla.Core.Abstractions` and `Medinilla.Adapters.Grpc.Contracts`.
- `Medinilla.Gateway` references only `Medinilla.Core.Abstractions`.
- Transports, Gateway and Webhooks never reference a core or each other.

## Background work

Components never start background work. Each component registers its services through `Add…()` and exports an opt-in `Add…Worker()` extension; only the host calls it. This keeps registration side-effect free so a loop a host did not ask for can never pop messages, and lets each host decide concurrency, timing, and which replica runs a worker.

| Worker entry point | Component | Unit of work it drives |
| --- | --- | --- |
| `AddOcppCallTimeoutSweeperWorker()` | `Core.Ocpp201` | `IOcppCallTimeoutSweeper.SweepAsync` |
| `AddRedisIngressWorker()` | `Transport.Redis` | `ICoreMessageSource.ReceiveAsync` → `CoreMessageDispatcher.DispatchAsync` |
| `AddRedisDeliveryWorker()` | `Transport.Redis` | `RedisDeliveryReader.ReadOnceAsync` → `IChargerConnections.SendAsync` |
| `AddInProcessReadyWorker()` | `Transport.InProcess` | `InProcessReadyReader.ReadAsync` → keyed `IOcppCallRouter.DispatchReadyAsync` |
| `AddWebhookDeliveryWorker()` | `Transport.Webhooks` | `IChargerEventFeed.ReadAsync` → `WebhookDeliveryProcessor.ProcessAsync` |

Endpoints are different: they are driven by incoming traffic, so the component owns them through `Map…()`.

## Host compositions

### Gateway host (`src/Services/Medinilla.Core.WebApi/HostComposition.cs`)

```csharp
public static void Configure(IServiceCollection services, IConfiguration configuration)
{
    services.TryAddSingleton(configuration);
    services.AddOcppWebSocketGateway();
    services.AddRedisTransport(o =>
    {
        o.Uri = configuration["Redis:Uri"] ?? o.Uri;
        o.IngressChannel = configuration["Comms:RequestQueue"] ?? o.IngressChannel;
    }).ForGateway();
    services.AddRedisDeliveryWorker();
}
```

### Core host (`src/Services/Medinilla.Core.Service/HostComposition.cs`)

```csharp
public static void Configure(IServiceCollection services, IConfiguration configuration)
{
    services.TryAddSingleton(configuration);
    services.AddOcpp201(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
    services.AddRedisTransport(o =>
    {
        o.Uri = configuration["Redis:Uri"] ?? o.Uri;
        o.IngressChannel = configuration["RequestQueue"] ?? o.IngressChannel;
        o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
        o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
    }).ForCore().ForEventPublisher();
    services.AddGrpcAdapter();
    services.AddRedisIngressWorker();
    services.AddOcppCallTimeoutSweeperWorker();
}
```

### Webhooks host (`src/Services/Medinilla.Webhooks.Service/HostComposition.cs`)

```csharp
public static void Configure(IServiceCollection services, IConfiguration configuration)
{
    services.TryAddSingleton(configuration);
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
    services.TryAddSingleton(configuration);
    services.AddOcpp201(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
    services.AddOcppWebSocketGateway();
    services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
    services.AddGrpcAdapter();
    services.AddInProcessTransport();
    services.AddInProcessReadyWorker();
    services.AddOcppCallTimeoutSweeperWorker();
    services.AddWebhookDeliveryWorker();
}
```

## InProcess or Redis

Use `Medinilla.Transport.InProcess` for one replica running in a single process with all state in memory and no Redis (the monolith). Use `Medinilla.Transport.Redis` when there are several replicas or separate hosts, so routing, sequencing state and events live on Redis.

## Composition tests

Each host's registrations are protected by the composition tests in `src/Tests/Medinilla.Services.Tests` (`GatewayCompositionShould`, `CoreCompositionShould`, `WebhooksCompositionShould`, `MonolithCompositionShould`).
