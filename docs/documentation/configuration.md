---
title: Configuration
description: Config keys and dependency injection wiring.
sidebar_position: 11
---

# Configuration

## Gateway host (`Medinilla.Core.WebApi`)

`src/Services/Medinilla.Core.WebApi/appsettings.json`

```json
{
  "Ocpp": {
    "Sequencing": {
      "InboundQueueLimit": 3,
      "CallTimeout": "00:01:30",
      "SweepInterval": "00:00:05"
    }
  },
  "Comms": {
    "RequestQueue": "medinilla.core.request"
  }
}
```

| Key | Read by | Missing |
| --- | --- | --- |
| `Ocpp:Sequencing` | `AddOcppJSequencing()` → `OcppJSequencingOptions` | Falls back to the option defaults (`3`, `00:01:30`, `00:00:05`) |
| `Comms:RequestQueue` | `HostComposition.Configure` → `RedisTransportOptions.WorkQueue` | Falls back to the option default (`medinilla.core.request`) |
| `Redis:Uri` | `HostComposition.Configure` → `RedisTransportOptions.Uri` | Falls back to `localhost:6379` |

`Program.cs` listens on port 5033 with HTTP/1. `GatewayOptions.Protocols` is configured in code through `AddOcppWebSocketGateway(o => ...)` and defaults to `["ocpp2.0.1", "ocpp1.6"]`. The endpoint picks the first configured protocol the charger offered; without a common subprotocol it accepts without a subprotocol header, closes the socket with `ProtocolError`, and creates no session. `IChargerAuthenticator` defaults to allow-all; register another implementation to replace it.

## Core host (`Medinilla.Core.Service`)

`src/Services/Medinilla.Core.Service/settings.json`, embedded as a resource and added to configuration in `Program.cs`. `Program.cs` loads it into a separate `ConfigurationBuilder` and inserts it at index 0 of `builder.Configuration.Sources` as a `ChainedConfigurationSource`, so it is the **lowest-priority** source: `appsettings.json`, environment variables and the command line override it.

```json
{
  "RequestQueue": "medinilla.core.request",
  "ConnectionStrings": {
    "MedinillaCore": "..."
  }
}
```

| Key | Read by | Missing |
| --- | --- | --- |
| `ConnectionStrings:MedinillaCore` | `HostComposition.Configure` → `MedinillaCoreOptions.ConnectionString` | Passed as `null`; Npgsql fails when the context is used |
| `RequestQueue` | `HostComposition.Configure` → `RedisTransportOptions.WorkQueue` | Falls back to the option default |
| `Webhooks:EventsStream` | `HostComposition.Configure` → `RedisTransportOptions.Events.Stream` | Falls back to `medinilla:{webhooks}:events` |
| `Webhooks:PayloadField` | `HostComposition.Configure` → `RedisTransportOptions.Events.PayloadField` | Falls back to `payload` |
| `Redis:Uri` | `HostComposition.Configure` → `RedisTransportOptions.Uri` | Falls back to `localhost:6379` |

`appsettings.json` also holds Serilog settings, the `Webhooks:EventsStream` and `Webhooks:PayloadField` values, and the Kestrel gRPC endpoint (`http://127.0.0.1:5005`, HTTP/2). It has no `Ocpp:Sequencing` section: the core host has no sockets and does not register sequencing.

`MedinillaCoreOptions` (`src/Core/Medinilla.Core/Configuration/MedinillaCoreOptions.cs`) is passed to `AddMedinillaCore`:

```csharp
public sealed class MedinillaCoreOptions
{
    public string? ConnectionString { get; set; }
    public Action<DbContextOptionsBuilder>? ConfigureDbContext { get; set; }
}
```

`AddMedinillaCore` registers `MedinillaOcppDbContext` (Npgsql, migrations assembly `Medinilla.Persistence`), `AddOcppJson()`, authorization algorithms, kernel services (including the scoped `ICommandExecutionService`, backed directly by `MedinillaOcppDbContext`), event emitter/mappers and `AuthorizationAlgorithmFactory`. The kernel maps `CommandExecution` to table `core_command_executions` (indexed on `MessageId`) in `MedinillaOcppDbContext.OnModelCreating`.

`AddOcpp201()` registers the OCPP 2.0.1 profile with `AddOcppProtocol`: the keyed `OcppProtocolProfile`, `IOcppCallRouter` (`OcppCallRouter`), `IOcppActionsFactory` (`OcppActionsFactory`) and `IOcppChargerCommandFactory` (`OcppChargerCommandsFactory`) for `OcppProtocols.Ocpp201` (`"ocpp2.0.1"`), plus the keyed 2.0.1 actions and commands, `Ocpp201EntityModelContributor`, `ChargerOperations` as keyed `IChargerOperations` and module services. `AddOcpp16()` registers the same keyed profile, router and factories for `OcppProtocols.Ocpp16` (`"ocpp1.6"`), plus the 1.6 `BootNotification`, `Heartbeat`, `StatusNotification` and `DataTransfer` actions. No unkeyed registration of the router, factories, actions, commands or profile remains. See [Architecture → Kernel and modules](./architecture.md#kernel-and-modules).

### Call sequencing options

`OcppJSequencingOptions` (`src/Core/Medinilla.Sequencing/OcppJSequencingOptions.cs`) is bound from `Ocpp:Sequencing` by `AddOcppJSequencing()` when an `IConfiguration` is available. It is used in the gateway hosts (`Medinilla.Core.WebApi` and `Medinilla.Monolith`).

```json
{
  "Ocpp": {
    "Sequencing": {
      "InboundQueueLimit": 3,
      "CallTimeout": "00:01:30",
      "SweepInterval": "00:00:05"
    }
  }
}
```

| Setting | Default | Meaning |
| --- | --- | --- |
| `InboundQueueLimit` | 3 | Max queued inbound CALLs per socket, not counting the one in flight. When full, the socket's queue returns `CALLERROR` (`GenericError`, `"Inbound queue full."`) for the socket to write. |
| `CallTimeout` | 90 seconds (`00:01:30`) | How long an inbound or outbound lane may stay busy before `Sweep` clears it. |
| `SweepInterval` | 5 seconds (`00:00:05`) | How often each socket's sweep timer calls `Sweep`. |

The remaining sequencing constants live in `OcppSequencing` (`src/Core/Medinilla.Core.Abstractions/Sequencing/SequencingTypes.cs`): `RoutingEntryTtl` (1 hour), `RouteTtl` (90 seconds) and `RouteRefreshInterval` (30 seconds).

## Webhooks host (`Medinilla.Webhooks.Service`)

`src/Services/Medinilla.Webhooks.Service/appsettings.json` — `Webhooks` section.

| Key | Read by | Purpose |
| --- | --- | --- |
| `Webhooks:RedisUri` | `HostComposition.Configure` → `RedisTransportOptions.Uri` | Redis URI for the event feed (fallback `localhost:6379`) |
| `Webhooks:EventsStream` | `HostComposition.Configure` → `RedisTransportOptions.Events.Stream` | Stream name (fallback `medinilla:{webhooks}:events`) |
| `Webhooks:PayloadField` | `HostComposition.Configure` → `RedisTransportOptions.Events.PayloadField` | Stream field holding the payload (fallback `payload`) |
| `Webhooks:ConsumerGroup` | `HostComposition.Configure` → `RedisTransportOptions.Events.ConsumerGroup` | Consumer group (fallback `medinilla.webhooks`) |
| `Webhooks:ConsumerName` | `HostComposition.Configure` → `RedisTransportOptions.Events.ConsumerName` | Optional stable consumer name; unset generates one per process |
| `Webhooks:ReadBatchSize`, `IdleReadDelayMilliseconds`, `ErrorBackoffSeconds`, `MaxConcurrency`, `HttpTimeoutSeconds` | `WebhookOptions` | Worker and HTTP client tuning |
| `Webhooks:Secrets`, `Webhooks:Subscriptions` | `WebhookOptions` | Signing secrets and delivery endpoints |

`WebhookOptions` (`Medinilla.Transport.Webhooks/Configuration/WebhookOptions.cs`) binds `SectionName = "Webhooks"`. Signing secrets come from `WebhookOptions.Secrets` (bound from `Webhooks:Secrets:<ref>`, with case-insensitive keys); when a subscription's `SigningSecretRef` has no configured secret, it falls back to the `MEDINILLA_WEBHOOK_SECRET_<REF>` environment variable (non-alphanumeric characters in the reference become `_` and letters are uppercased). A missing secret for an enabled subscription fails startup.

## Monolith host (`Medinilla.Monolith`)

`src/Services/Medinilla.Monolith/appsettings.json` has `ConnectionStrings:MedinillaCore`, the `Ocpp:Sequencing` section, and the `Webhooks` section. No Redis settings are used. `Program.cs` serves WebSockets on 5033 (HTTP/1) and gRPC on 5005 (HTTP/2).

## Redis

`RedisTransportOptions` (`Medinilla.Transport.Redis/RedisTransportOptions.cs`) is passed by the host:

| Property | Default | Purpose |
| --- | --- | --- |
| `Uri` | `localhost:6379` | Redis endpoint |
| `WorkQueue` | `medinilla.core.request` | Work queue list consumed by the core (renamed from the old ingress name; list name unchanged) |
| `Events.Stream` | `medinilla:{webhooks}:events` | Event stream |
| `Events.PayloadField` | `payload` | Stream entry payload field |
| `Events.ConsumerGroup` | `medinilla.webhooks` | Event consumer group |
| `Events.ConsumerName` | `null` | Unique consumer name per process when unset |

There is no embedded Redis settings file; hosts pass values through `AddRedisTransport(o => ...)`; see [Transport](./transport.md). The Redis client uses StackExchange.Redis's default `AbortOnConnectFail = true`, and the distributed compose stack orders startup after a Redis healthcheck; see [Containers](../../docker/README.md).

## DI — Gateway host

`src/Services/Medinilla.Core.WebApi/HostComposition.cs`

```csharp
services.AddOcppWebSocketGateway();
services.AddRedisTransport(o =>
{
    o.Uri = configuration["Redis:Uri"] ?? o.Uri;
    o.WorkQueue = configuration["Comms:RequestQueue"] ?? o.WorkQueue;
}).ForGateway();
services.AddRedisDeliveryWorker();
services.AddOcppJSequencing();
```

`AddOcppJSequencing()` registers the transient `IOcppMessageQueue` (`OcppJMessageQueue`) used by `ChargerSocket` and binds `Ocpp:Sequencing`; a gateway host without it fails at startup because `ChargerSocket` cannot be resolved. `Program.cs` also calls `app.UseWebSockets()` and `app.MapOcppWebSocketGateway()`.

## DI — Core host

`src/Services/Medinilla.Core.Service/HostComposition.cs`

```csharp
services.AddMedinillaCore(o => o.ConnectionString = configuration.GetConnectionString("MedinillaCore"));
services.AddOcpp201();
services.AddOcpp16();
services.AddRedisTransport(o =>
{
    o.Uri = configuration["Redis:Uri"] ?? o.Uri;
    o.WorkQueue = configuration["RequestQueue"] ?? o.WorkQueue;
    o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
    o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
}).ForCore().ForEventPublisher();
services.AddGrpcAdapter();
services.AddRedisWorkQueueWorker();
```

`Program.cs` also calls `app.MapGrpcAdapter()`.

## DI — Webhooks host and Monolith

`src/Services/Medinilla.Webhooks.Service/HostComposition.cs` registers `AddWebhooks(...)`, `AddRedisTransport(...).ForEventConsumer()`, and `AddWebhookDeliveryWorker()`.

`src/Services/Medinilla.Monolith/HostComposition.cs` registers `AddMedinillaCore(...)`, `AddOcpp201()`, `AddOcpp16()`, `AddOcppWebSocketGateway()`, `AddWebhooks(...)`, `AddGrpcAdapter()`, `AddInProcessTransport()`, `AddWebhookDeliveryWorker()`, and `AddOcppJSequencing()`. `Program.cs` maps both the WebSocket gateway and gRPC adapter. The in-process transport runs no work-queue worker; its ingress calls the keyed router directly, its transport calls `IChargerConnections` directly, and each `ChargerSocket` owns a transient `IOcppMessageQueue` with its own sweep timer.

## Extension methods

| Component | Extensions |
| --- | --- |
| `Medinilla.Core.Abstractions` | `AddOcppJson()` (called by `AddMedinillaCore`) |
| `Medinilla.Core` | `AddMedinillaCore(Action<MedinillaCoreOptions>?)`, `AddOcppProtocol(OcppProtocolProfile)` |
| `Medinilla.Core.Ocpp201` | `AddOcpp201()` |
| `Medinilla.Core.Ocpp16` | `AddOcpp16()` |
| `Medinilla.Gateway` | `AddOcppWebSocketGateway(Action<GatewayOptions>?)`, `MapOcppWebSocketGateway(pattern)` |
| `Medinilla.Sequencing` | `AddOcppJSequencing(Action<OcppJSequencingOptions>?)` |
| `Medinilla.Transport.Redis` | `AddRedisTransport(Action<RedisTransportOptions>?)` → `.ForGateway()` / `.ForCore()` / `.ForEventPublisher()` / `.ForEventConsumer()`, `AddRedisWorkQueueWorker()`, `AddRedisDeliveryWorker()` |
| `Medinilla.Transport.InProcess` | `AddInProcessTransport()` |
| `Medinilla.Transport.Webhooks` | `AddWebhooks(Action<WebhookOptions>)`, `AddWebhookDeliveryWorker()` |
| `Medinilla.Adapters.Grpc` | `AddGrpcAdapter()`, `MapGrpcAdapter()` |

Add-role methods register services and do not start background work themselves. `ForGateway()` registers the `GatewayRouteKeeper` hosted service (started by host startup), and each `ChargerSocket` runs its queue sweep timer. `AddOcppJSequencing()` registers only the transient `IOcppMessageQueue`. See [Components](./components.md).

## Scaling

| Change | Effect |
| --- | --- |
| Add a WebApi replica | New instance ID and delivery channel, no config change; each replica runs its own delivery worker, owns the routes for its sockets, and keeps one sequencing queue per socket in memory |
| Add a Core.Service replica | Competes for the work queue; each message goes to one consumer; Redis route and routing state is shared |
| Restart a WebApi replica | New instance ID and delivery channel; its in-memory per-socket queues and route keeper state are lost with its sockets; stale charger route entries expire after 90 seconds and routing entries after 1 hour |
| Scale the Monolith | It is single-replica with in-memory state; use the Redis transport for more than one replica |
