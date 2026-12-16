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
  "Comms": {
    "RequestQueue": "medinilla.core.request"
  }
}
```

| Key | Read by | Missing |
| --- | --- | --- |
| `Comms:RequestQueue` | `HostComposition.Configure` → `RedisTransportOptions.IngressChannel` | Falls back to the option default (`medinilla.core.request`) |
| `Redis:Uri` | `HostComposition.Configure` → `RedisTransportOptions.Uri` | Falls back to `localhost:6379` |

`Program.cs` listens on port 5033 with HTTP/1. `GatewayOptions.Protocols` is configured in code through `AddOcppWebSocketGateway(o => ...)` and defaults to `["ocpp2.0.1"]`. `IChargerAuthenticator` defaults to allow-all; register another implementation to replace it.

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
| `ConnectionStrings:MedinillaCore` | `HostComposition.Configure` → `Ocpp201Options.ConnectionString` | Passed as `null`; Npgsql fails when the context is used |
| `RequestQueue` | `HostComposition.Configure` → `RedisTransportOptions.IngressChannel` | Falls back to the option default |
| `Webhooks:EventsStream` | `HostComposition.Configure` → `RedisTransportOptions.Events.Stream` | Falls back to `medinilla:{webhooks}:events` |
| `Webhooks:PayloadField` | `HostComposition.Configure` → `RedisTransportOptions.Events.PayloadField` | Falls back to `payload` |
| `Redis:Uri` | `HostComposition.Configure` → `RedisTransportOptions.Uri` | Falls back to `localhost:6379` |

`appsettings.json` also holds Serilog settings, the `Webhooks:EventsStream` and `Webhooks:PayloadField` values, and the Kestrel gRPC endpoint (`http://127.0.0.1:5005`, HTTP/2).

`Ocpp201Options` (`src/Core/Medinilla.Core.Ocpp201/Ocpp201Options.cs`) is passed to `AddOcpp201`:

```csharp
public sealed class Ocpp201Options
{
    public string? ConnectionString { get; set; }
    public Action<DbContextOptionsBuilder>? ConfigureDbContext { get; set; }
}
```

`AddOcpp201` registers the `MedinillaOcppDbContext` (Npgsql, migrations assembly `Medinilla.Core.Ocpp201`), actions, commands, services, keyed `IOcppCallRouter`, sequencer and sweeper. `ICommandExecutionService` (the command audit service) is registered by `AddOcpp201()` as a scoped dependency. It depends on the transient `CommandExecutionUnitOfWork`, which uses `MedinillaOcppDbContext` and a `GenericRepository<CommandExecution>` (`IRepository<CommandExecution>`). The `CommandExecution` entity is mapped to table `core_command_executions` (indexed on `MessageId`) in `MedinillaOcppDbContext.OnModelCreating`. Without `AddOcpp201()` the audit pipeline will fail at runtime.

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

`src/Services/Medinilla.Monolith/appsettings.json` has `ConnectionStrings:MedinillaCore` and the `Webhooks` section. No Redis settings are used. `Program.cs` serves WebSockets on 5033 (HTTP/1) and gRPC on 5005 (HTTP/2).

## Redis

`RedisTransportOptions` (`Medinilla.Transport.Redis/RedisTransportOptions.cs`) is passed by the host:

| Property | Default | Purpose |
| --- | --- | --- |
| `Uri` | `localhost:6379` | Redis endpoint |
| `IngressChannel` | `medinilla.core.request` | Ingress list consumed by the core |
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
    o.IngressChannel = configuration["Comms:RequestQueue"] ?? o.IngressChannel;
}).ForGateway();
services.AddRedisDeliveryWorker();
```

`Program.cs` also calls `app.UseWebSockets()` and `app.MapOcppWebSocketGateway()`.

## DI — Core host

`src/Services/Medinilla.Core.Service/HostComposition.cs`

```csharp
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
```

`Program.cs` also calls `app.MapGrpcAdapter()`.

## DI — Webhooks host and Monolith

`src/Services/Medinilla.Webhooks.Service/HostComposition.cs` registers `AddWebhooks(...)`, `AddRedisTransport(...).ForEventConsumer()`, and `AddWebhookDeliveryWorker()`.

`src/Services/Medinilla.Monolith/HostComposition.cs` registers `AddOcpp201(...)`, `AddOcppWebSocketGateway()`, `AddWebhooks(...)`, `AddGrpcAdapter()`, `AddInProcessTransport()`, `AddInProcessReadyWorker()`, `AddOcppCallTimeoutSweeperWorker()`, and `AddWebhookDeliveryWorker()`. `Program.cs` maps both the WebSocket gateway and gRPC adapter.

## Extension methods

| Component | Extensions |
| --- | --- |
| `Medinilla.Core.Abstractions` | `AddOcppJson()` (called by `AddOcpp201`) |
| `Medinilla.Core.Ocpp201` | `AddOcpp201(Action<Ocpp201Options>?)`, `AddOcppCallTimeoutSweeperWorker()` |
| `Medinilla.Gateway` | `AddOcppWebSocketGateway(Action<GatewayOptions>?)`, `MapOcppWebSocketGateway(pattern)` |
| `Medinilla.Transport.Redis` | `AddRedisTransport(Action<RedisTransportOptions>?)` → `.ForGateway()` / `.ForCore()` / `.ForEventPublisher()` / `.ForEventConsumer()`, `AddRedisIngressWorker()`, `AddRedisDeliveryWorker()` |
| `Medinilla.Transport.InProcess` | `AddInProcessTransport()`, `AddInProcessReadyWorker()` |
| `Medinilla.Transport.Webhooks` | `AddWebhooks(Action<WebhookOptions>)`, `AddWebhookDeliveryWorker()` |
| `Medinilla.Adapters.Grpc` | `AddGrpcAdapter()`, `MapGrpcAdapter()` |

Add-role methods only register services; they never start background work. See [Components](./components.md).

## Scaling

| Change | Effect |
| --- | --- |
| Add a WebApi replica | New instance ID and delivery channel, no config change; each replica runs its own delivery worker |
| Add a Core.Service replica | Competes for the ingress and ready lists; each message goes to one consumer; Redis active keys and queues coordinate calls |
| Restart a WebApi replica | New instance ID and delivery channel; old charger location entries expire after 5 minutes and active call keys after 100 seconds |
| Scale the Monolith | It is single-replica with in-memory state; use the Redis transport for more than one replica |
