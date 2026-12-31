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
| `Medinilla.Core.Abstractions` | Kernel abstractions: ports (`IOcppCallRouter`, `OcppProtocols`, `Sequencing/*` route table, routing table, transport and constants, `Transport/IChargerIngress`, `IChargerConnections`, `IOcppMessageQueue`/`OcppQueueActions`, `ChargerSession`, `Events/IChargerEventPublisher`, `IChargerEventFeed`, `Security/IChargerCredentialSource`, `IChargerCredentialNotifier`, `IChargerCredentialLoginReporter`, `IChargerCredentialRotationService`), `ChargerCredentialHasher`/`ChargerCredentialRecord`, OCPP-J framing (`WAMP/`, `OcppMessageParser`, `OcppPayloadSerializer`), event protos (`Protos/events`) | `AddOcppJson()` |
| `Medinilla.Core` | Protocol-free kernel: domain model and `MedinillaOcppDbContext` (`DataAccess/Relational/`), shared services (`Services/`, including `ChargerProvisioningService` for provisioning and credential rotation), authorization (`Authorization/`), events and mappers (`Events/`), shared call router and protocol contracts (`Routing/`) | `AddMedinillaCore(o => o.ConnectionString = …)`, `AddOcppProtocol(profile)` |
| `Medinilla.Logging` | Shared Serilog defaults in embedded `logging.json` (lowest priority) merged with host configuration: console and Loki sinks, levels | `WithLoggingDefaults(IConfiguration, IHostEnvironment, string appName)`, `AddMedinillaLogging(IConfiguration, IHostEnvironment, string appName)` |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 module: DTOs in `DataTypes/`, actions in `Actions/`, commands in `Commands/`, module models and `Ocpp201EntityModelContributor` in `DataAccess/`, module services in `v1/Services/` | `AddOcpp201()` |
| `Medinilla.Core.Ocpp16` | OCPP 1.6 module: DTOs in `DataTypes/`, actions in `Actions/`, commands in `Commands/`, configuration key rules in `Configuration/`, module models and `Ocpp16EntityModelContributor` in `DataAccess/`, module services in `Services/` (`Ocpp16ConfigurationStore` for stored configuration keys and pending changes, `Ocpp16ConfigurationOperations` for the 1.6 configuration, availability, cache and connector-unlock commands, stored configuration and `AuthorizationKey` rotation, `TransactionService`, and keyed `IChargerOperations` in `ChargerOperations` for remote start, remote stop and reset), interfaces in `Interfaces/` | `AddOcpp16()` |
| `Medinilla.Persistence` | EF migrations and design-time factory (`MedinillaOcppDbContextFactory`) | none |
| `Medinilla.Gateway` | WebSocket gateway: `ChargerSocket` (owns one `IOcppMessageQueue` and does all socket I/O), `ConnectionRegistry : IChargerConnections`, minimal-API endpoint `/ws/{clientIdentifier}`, `GatewayOptions` (`Protocols`, `AllowAnonymous`, `AllowInsecureTransport`, `TrustedProxies`), `BasicChargerAuthenticator` default (`AllowAllChargerAuthenticator` with `AllowAnonymous`), forwarded-header middleware | `AddOcppWebSocketGateway(IConfiguration, IHostEnvironment?)` / `AddOcppWebSocketGateway(o?)`, `MapOcppWebSocketGateway()`, `UseOcppGatewayForwardedHeaders()` |
| `Medinilla.Sequencing` | Per-socket OCPP-J call sequencing at the gateway. `OcppJMessageQueue : IOcppMessageQueue` holds in-memory inbound and outbound lanes per socket with FIFOs, hand-over, inbound queue limit and timeouts; it returns `OcppQueueActions` (frames for Core, frames for the charger) and performs no I/O. `ChargerSocket` drives it, including the sweep timer. | `AddOcppJSequencing(o?)` registers a transient `IOcppMessageQueue`, binds `OcppJSequencingOptions` from `Ocpp:Sequencing` when `IConfiguration` is registered, and adds `TimeProvider.System` when no `TimeProvider` is registered |
| `Medinilla.Transport.Redis` | Redis transport. `RedisTransportOptions { Uri, WorkQueue, CredentialTtl, CredentialRequestTimeout, Events { Stream, PayloadField, ConsumerGroup, ConsumerName } }`. Roles: `Gateway/` (`RedisChargerIngress`, `GatewayRouteKeeper`, `InstanceIdentifier`, `RedisDeliveryReader` + worker, `RedisChargerCredentialSource`, `RedisChargerCredentialLoginReporter`, `CredentialRequestTracker`, `RedisCredentialDisconnectSubscriber`), `Core/` (`CoreMessageDispatcher`, `ChargerTransport`, `RedisRoutingTable`, `RedisChargerRouteTable`, `RedisCredentialRequestHandler`, `KeyLoginReportHandler`, `OcppCommsHandler`, `RedisChargerCredentialNotifier`, work-queue worker), `Credentials/` (cache, keys, disconnect broadcaster, credential proto mapping), `Events/` (`RedisChargerEventPublisher`, `RedisChargerEventFeed`). `Messaging/` holds the RealTime queue primitives (see [Transport](./transport.md)): `IMessagePublisher` and `AddRedisMessaging` are in `Medinilla.RealTime`; `IReceiver`, `RedisSender`, `RedisReceiver` and `RedisUtils` are in `Medinilla.RealTime.Redis`. Wire protos in `Protos/comms` (C# namespace `Medinilla.Transport.Redis.Comms`) | `AddRedisTransport(o).ForGateway()/.ForCore()/.ForEventPublisher()/.ForEventConsumer()`, `AddRedisWorkQueueWorker()`, `AddRedisDeliveryWorker()` |
| `Medinilla.Transport.InProcess` | One process, one replica, in-memory state, no Redis. `InProcessChargerIngress` calls the keyed `IOcppCallRouter` directly; `InProcessChargerTransport` sends through `IChargerConnections`; `InMemoryChargerRouteTable` and `InMemoryRoutingTable` keep state in memory; `InMemoryEventChannel` backs both event ports; no work queue. | `AddInProcessTransport()` |
| `Medinilla.Transport.Webhooks` | Webhook delivery: `WebhookDeliveryProcessor`, dispatcher, signer, subscriptions; reads `IChargerEventFeed`, knows nothing about Redis | `AddWebhooks(o => …)`, `AddWebhookDeliveryWorker()` |
| `Medinilla.Adapters.Grpc` | gRPC services `MedinillaGrpc` (command RPCs; `Reset`, `RequestStartTransaction` and `RequestStopTransaction` dispatch through `IChargerCommandService` to the keyed protocol operations for both OCPP versions, `SetVariables`, `GetVariables` and `GetBaseReport` target OCPP 2.0.1, and `FetchExecutedCommands` reads the command audit), `Ocpp16Grpc` (OCPP 1.6 configuration, availability, cache and connector-unlock commands, stored configuration and `AuthorizationKey` rotation), `MedinillaQueryGrpc` and `ProvisioningGrpc` (in `Services/`), and the gRPC-to-OCPP/query mappings (`Mapping/ocpp`, `Mapping/query`) | `AddGrpcAdapter()`, `MapGrpcAdapter()` |
| `Medinilla.Adapters.Grpc.Contracts` | gRPC protos; C# namespaces `Medinilla.Adapters.Grpc.Contracts[.Service/.Query/.Provisioning]` | none |

Hosts (`src/Services/`): each has a `HostComposition.Configure(services, configuration)` with the host's registrations; `Program.cs` handles bootstrap, logging registration (`AddMedinillaLogging`), middleware and `Map…()`.

- `Medinilla.Core.WebApi` — gateway host, port 5033 HTTP/1. Gateway + `ForGateway()` + delivery worker + sequencing. Config `Comms:RequestQueue`, `Ocpp:Sequencing`, optional `Redis:Uri`, `Gateway` section (development settings enable anonymous access and insecure transport).
- `Medinilla.Core.Service` — core host, gRPC on `http://127.0.0.1:5005` HTTP/2 (Kestrel endpoint in `appsettings.json`). `AddMedinillaCore` + `AddOcpp201` + `AddOcpp16` + `ForCore().ForEventPublisher()` + gRPC adapter + work-queue worker. No sequencing: it has no sockets. Config `ConnectionStrings:MedinillaCore`, `RequestQueue` (embedded `settings.json`), `Webhooks:EventsStream`, `Webhooks:PayloadField`, optional `Redis:Uri`, `Redis:CredentialTtl`, `Provisioning:AutoRegisterAccountName` (Development only).
- `Medinilla.Webhooks.Service` — worker host. Webhooks + `ForEventConsumer()` + delivery worker. Config `Webhooks:*` including `RedisUri`, `EventsStream`, `PayloadField`, `ConsumerGroup`, optional `ConsumerName`, `Secrets`, `Subscriptions`.
- `Medinilla.Monolith` — one replica, no Redis; WebSocket on 5033 HTTP/1, gRPC on 5005 HTTP/2. Kernel + Ocpp201 + Ocpp16 + Gateway + Webhooks + gRPC + InProcess transport + webhook worker + sequencing; replaces `IChargerCredentialNotifier` with `GatewayChargerCredentialNotifier`. Config `ConnectionStrings:MedinillaCore`, `Ocpp:Sequencing`, `Webhooks` section, `Gateway` section, `Provisioning:AutoRegisterAccountName` (Development only).

## Dependency rules

See [Architecture → Kernel and modules](./architecture.md#kernel-and-modules) for the kernel, module and
project dependency structure, the keyed protocol registration, and the architecture test that enforces it.

## Background work

Components usually register their services through `Add…()` and export an opt-in `Add…Worker()` extension; only the host calls the worker extension. `ForGateway()` is the exception: it registers `GatewayRouteKeeper` and `RedisCredentialDisconnectSubscriber` as hosted services as part of the role. Other registrations start no loop, so a loop a host did not ask for can never pop messages, and each host decides concurrency, timing, and which replica runs a worker. `AddOcppJSequencing()` registers the transient `IOcppMessageQueue`, binds `OcppJSequencingOptions` from `Ocpp:Sequencing` when `IConfiguration` is registered, and adds `TimeProvider.System` when no `TimeProvider` is registered; each `ChargerSocket` runs its own sweep timer against its queue.

| Worker entry point | Component | Unit of work it drives |
| --- | --- | --- |
| `ForGateway()` (registers `GatewayRouteKeeper` and `RedisCredentialDisconnectSubscriber` as hosted services) | `Transport.Redis` | `GatewayRouteKeeper.RefreshTrackedRoutesAsync` every `OcppSequencing.RouteRefreshInterval` (30 seconds); `RedisCredentialDisconnectSubscriber` listens for credential disconnects, closes local connections on revoke, and on key change closes those with an older (or no) credential key version |
| `AddRedisWorkQueueWorker()` | `Transport.Redis` | `IReceiver.ReceiveAsync(options.WorkQueue)` → `CoreMessageDispatcher.DispatchAsync` |
| `AddRedisDeliveryWorker()` | `Transport.Redis` | `RedisDeliveryReader.ReadOnceAsync` → `IChargerConnections.SendAsync`, and completes pending credential replies |
| `AddWebhookDeliveryWorker()` | `Transport.Webhooks` | `IChargerEventFeed.ReadAsync` → `WebhookDeliveryProcessor.ProcessAsync` |

The in-process transport starts no worker. `InProcessChargerIngress` calls the keyed `IOcppCallRouter` directly; in the monolith each `ChargerSocket` owns its queue and sweep timer.

Endpoints are different: they are driven by incoming traffic, so the component owns them through `Map…()`.

## Host compositions

### Gateway host (`src/Services/Medinilla.Core.WebApi/HostComposition.cs`)

```csharp
public static void Configure(
    IServiceCollection services,
    IConfiguration configuration,
    IHostEnvironment? environment = null)
{
    services.AddOcppWebSocketGateway(configuration, environment);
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
public static void Configure(
    IServiceCollection services,
    IConfiguration configuration,
    IHostEnvironment? environment = null)
{
    var autoRegisterAccountName = ReadAutoRegisterAccountName(configuration, environment);
    services.AddMedinillaCore(o =>
    {
        o.ConnectionString = configuration.GetConnectionString("MedinillaCore");
        o.AutoRegisterAccountName = autoRegisterAccountName;
    });
    services.AddOcpp201();
    services.AddOcpp16();
    services.AddRedisTransport(o =>
    {
        o.Uri = configuration["Redis:Uri"] ?? o.Uri;
        o.WorkQueue = configuration["RequestQueue"] ?? o.WorkQueue;
        if (TimeSpan.TryParse(
                configuration["Redis:CredentialTtl"],
                CultureInfo.InvariantCulture,
                out var credentialTtl))
        {
            o.CredentialTtl = credentialTtl;
        }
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
public static void Configure(
    IServiceCollection services,
    IConfiguration configuration,
    IHostEnvironment? environment = null)
{
    var autoRegisterAccountName = ReadAutoRegisterAccountName(configuration, environment);
    services.AddMedinillaCore(o =>
    {
        o.ConnectionString = configuration.GetConnectionString("MedinillaCore");
        o.AutoRegisterAccountName = autoRegisterAccountName;
    });
    services.AddOcpp201();
    services.AddOcpp16();
    services.AddOcppWebSocketGateway(configuration, environment);
    services.Replace(ServiceDescriptor.Scoped<IChargerCredentialNotifier, GatewayChargerCredentialNotifier>());
    services.AddWebhooks(o => configuration.GetSection(WebhookOptions.SectionName).Bind(o));
    services.AddGrpcAdapter();
    services.AddInProcessTransport();
    services.AddWebhookDeliveryWorker();
    services.AddOcppJSequencing();
}
```

## InProcess or Redis

Use `Medinilla.Transport.InProcess` for one replica running in a single process with all state in memory and no Redis (the monolith). Use `Medinilla.Transport.Redis` when there are several replicas or separate hosts, so charger routes, routing and events live on Redis. In both cases `AddOcppJSequencing()` registers the transient `IOcppMessageQueue` (plus the sequencing options and `TimeProvider` described in [Sequencing](./sequencing.md)), and each `ChargerSocket` owns one queue and keeps its sequencing lanes in memory.

The in-process transport has no work queue and no work-queue worker. `InProcessChargerIngress` calls the keyed `IOcppCallRouter` directly and `InProcessChargerTransport` calls `IChargerConnections` directly. `InMemoryChargerRouteTable` and `InMemoryRoutingTable` hold route and routing entries in memory; routing entries expire after `OcppSequencing.RoutingEntryTtl` (1 hour). `InMemoryEventChannel` backs both `IChargerEventPublisher` and `IChargerEventFeed`. Each socket's queue has its own sweep timer started by `ChargerSocket`.

## Composition tests

Each host's registrations are protected by the composition tests in `src/Tests/Medinilla.Services.Tests` (`GatewayCompositionShould`, `CoreCompositionShould`, `WebhooksCompositionShould`, `MonolithCompositionShould`), `HostStartupShould` resolves each host's background services with scope validation, and `ArchitectureShould` protects the project reference rules. `GatewayAuthenticationCompositionShould` covers gateway option/environment guards and credential wiring, `ProvisioningCompositionShould` covers auto-registration configuration, and `KeyRotationDeploymentShould` covers credential rotation.
