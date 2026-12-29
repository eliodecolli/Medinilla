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

`Program.cs` listens on port 5033 with HTTP/1 and applies `UseOcppGatewayForwardedHeaders()` before
`UseWebSockets()`. `GatewayOptions` binds from the `Gateway` section through
`AddOcppWebSocketGateway(configuration, environment)`:

| Key | Default | Meaning |
| --- | --- | --- |
| `Gateway:Protocols` | `["ocpp2.0.1", "ocpp1.6"]` | Accepted subprotocols in preference order. Configuring the list replaces the default list; the endpoint picks the first configured protocol the charger offered. Without a common subprotocol it accepts without a subprotocol header, closes the socket with `ProtocolError`, and creates no session. |
| `Gateway:AllowAnonymous` | `false` | Uses `AllowAllChargerAuthenticator` instead of `BasicChargerAuthenticator`. Development only; the host refuses to start outside Development. |
| `Gateway:AllowInsecureTransport` | `false` | Allows plain `ws://` without a trusted proxy reporting TLS. Development only; the host refuses to start outside Development. |
| `Gateway:TrustedProxies` | `[]` | IP addresses or CIDR networks trusted for `X-Forwarded-For` and `X-Forwarded-Proto`. Empty ignores forwarded headers. An entry that is neither an IP address nor a CIDR network fails at startup; blank entries are ignored. |

The default `BasicChargerAuthenticator` requires HTTP Basic credentials for the URL identity. See
[Charger Authentication](./charger-authentication.md).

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
| `Redis:CredentialTtl` | `HostComposition.Configure` → `RedisTransportOptions.CredentialTtl` | Falls back to the option default (`00:10:00`); ignored when unparseable |
| `Provisioning:AutoRegisterAccountName` | `HostComposition.Configure` → `MedinillaCoreOptions.AutoRegisterAccountName` | `null` (auto-registration off). Development only; the host refuses to start outside Development |

`appsettings.json` holds the `Webhooks:EventsStream` and `Webhooks:PayloadField` values and the Kestrel gRPC endpoint (`http://127.0.0.1:5005`, HTTP/2). It has no `Serilog` section: logging uses the shared defaults. It has no `Ocpp:Sequencing` section: the core host has no sockets and does not register sequencing. `appsettings.Development.json` enables `Provisioning:AutoRegisterAccountName = "MedinillaTest-Core"` for local runs.

`MedinillaCoreOptions` (`src/Core/Medinilla.Core/Configuration/MedinillaCoreOptions.cs`) is passed to `AddMedinillaCore`:

```csharp
public sealed class MedinillaCoreOptions
{
    public string? ConnectionString { get; set; }
    public Action<DbContextOptionsBuilder>? ConfigureDbContext { get; set; }
    public string? AutoRegisterAccountName { get; set; }
}
```

When `ConfigureDbContext` is set, it replaces the default Npgsql configuration.

`AddMedinillaCore` registers `MedinillaOcppDbContext` (Npgsql, migrations assembly `Medinilla.Persistence`), `AddOcppJson()`, authorization algorithms, kernel services (including `ChargerProvisioningService`, exposed as `IChargerProvisioningService` and `IChargerCredentialRotationService`, and the scoped `ICommandExecutionService`, backed directly by `MedinillaOcppDbContext`), event emitter/mappers and `AuthorizationAlgorithmFactory`. The kernel maps `CommandExecution` to table `core_command_executions` (indexed on `MessageId`) in `MedinillaOcppDbContext.OnModelCreating`.

`AddOcpp201()` registers the OCPP 2.0.1 profile with `AddOcppProtocol`: the keyed `OcppProtocolProfile`, `IOcppCallRouter` (`OcppCallRouter`), `IOcppActionsFactory` (`OcppActionsFactory`) and `IOcppChargerCommandFactory` (`OcppChargerCommandsFactory`) for `OcppProtocols.Ocpp201` (`"ocpp2.0.1"`), plus the keyed 2.0.1 actions and commands, `Ocpp201EntityModelContributor`, `ChargerOperations` as keyed `IChargerOperations` and module services. `AddOcpp16()` registers the same keyed profile, router and factories for `OcppProtocols.Ocpp16` (`"ocpp1.6"`), plus `Ocpp16EntityModelContributor`, the keyed 1.6 actions (`BootNotification`, `Heartbeat`, `StatusNotification`, `DataTransfer`, `Authorize`, `StartTransaction`, `MeterValues`, `StopTransaction`), the keyed 1.6 commands (`RemoteStartTransaction`, `RemoteStopTransaction`, `Reset`, `GetConfiguration`, `ChangeConfiguration`, `UnlockConnector`, `ChangeAvailability`, `ClearCache`), `ChargerOperations` as keyed `IChargerOperations`, `ITransactionService` (`TransactionService`), `IOcpp16ConfigurationStore` (`Ocpp16ConfigurationStore`) and `IOcpp16ConfigurationOperations` (`Ocpp16ConfigurationOperations`). The 1.6 configuration operations and `ChangeConfiguration` command use the shared `IChargerCredentialRotationService` for `AuthorizationKey` rotation. No unkeyed registration of the router, factories, actions, commands, `IChargerOperations` or profile remains. See [Architecture → Kernel and modules](./architecture.md#kernel-and-modules).

### Call sequencing options

`OcppJSequencingOptions` (`src/Core/Medinilla.Sequencing/OcppJSequencingOptions.cs`) is bound from `Ocpp:Sequencing` by `AddOcppJSequencing()` when an `IConfiguration` is available; an optional `configure` delegate is applied after binding. It is used in the gateway hosts (`Medinilla.Core.WebApi` and `Medinilla.Monolith`).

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
| `CallTimeout` | 90 seconds (`00:01:30`) | Lifetime of a busy inbound or outbound lane. `Sweep` expires the lane at `CallTimeout` and advances to the next queued CALL. |
| `SweepInterval` | 5 seconds (`00:00:05`) | How often each socket's sweep timer calls `Sweep`. |

The remaining sequencing constants live in `OcppSequencing` (`src/Core/Medinilla.Core.Abstractions/Sequencing/SequencingTypes.cs`): `RoutingEntryTtl` (1 hour), `RouteTtl` (90 seconds) and `RouteRefreshInterval` (30 seconds). See [Sequencing](./sequencing.md) for lane behavior, timeout errors and disconnect handling.

## Webhooks host (`Medinilla.Webhooks.Service`)

`src/Services/Medinilla.Webhooks.Service/appsettings.json` — `Webhooks` section.

| Key | Read by | Purpose |
| --- | --- | --- |
| `Webhooks:RedisUri` | `HostComposition.Configure` → `RedisTransportOptions.Uri` | Redis URI for the event feed (fallback `localhost:6379`) |
| `Webhooks:EventsStream` | `HostComposition.Configure` → `RedisTransportOptions.Events.Stream` | Stream name (fallback `medinilla:{webhooks}:events`) |
| `Webhooks:PayloadField` | `HostComposition.Configure` → `RedisTransportOptions.Events.PayloadField` | Stream field holding the payload (fallback `payload`) |
| `Webhooks:ConsumerGroup` | `HostComposition.Configure` → `RedisTransportOptions.Events.ConsumerGroup` | Consumer group (fallback `medinilla.webhooks`) |
| `Webhooks:ConsumerName` | `HostComposition.Configure` → `RedisTransportOptions.Events.ConsumerName` | Optional stable consumer name; unset generates one per process |
| `Webhooks:ReadBatchSize`, `IdleReadDelayMilliseconds`, `ErrorBackoffSeconds`, `MaxConcurrency`, `HttpTimeoutSeconds` | `WebhookOptions` | Worker and HTTP client tuning (defaults `10`, `500`, `5`, `8`, `10`) |
| `Webhooks:Secrets`, `Webhooks:Subscriptions` | `WebhookOptions` | Signing secrets and delivery endpoints |

`WebhookOptions` (`Medinilla.Transport.Webhooks/Configuration/WebhookOptions.cs`) binds `SectionName = "Webhooks"`. Signing secrets come from `WebhookOptions.Secrets` (bound from `Webhooks:Secrets:<ref>`, with case-insensitive keys); when a subscription's `SigningSecretRef` has no configured secret, it falls back to the `MEDINILLA_WEBHOOK_SECRET_<REF>` environment variable (non-alphanumeric characters in the reference become `_` and letters are uppercased). A missing secret, missing or duplicate `Id`, or invalid absolute HTTP(S) `Url` for an enabled subscription fails startup; disabled entries are skipped.

The worker uses the shared `Medinilla.Logging` Serilog setup. Its `appsettings.json` overrides the default level to `Information` and adds a daily `logs/webhooks-<date>.log` file sink (14 kept) alongside the inherited console sink, relative to the working directory (in the Docker image `/app/logs`); shared level overrides, including `System.Net.Http.HttpClient` at `Warning`, apply. See [Logging](#logging).

## Monolith host (`Medinilla.Monolith`)

`src/Services/Medinilla.Monolith/appsettings.json` has `ConnectionStrings:MedinillaCore`, the `Ocpp:Sequencing` section, the `Webhooks` section and the `Serilog` section (sink overrides and additions only; levels come from the shared defaults). No Redis settings are used. `Program.cs` serves WebSockets on 5033 (HTTP/1) and gRPC on 5005 (HTTP/2). The monolith binds the same `Gateway` section as the gateway host (`Gateway:Protocols`, `Gateway:AllowAnonymous`, `Gateway:AllowInsecureTransport`, `Gateway:TrustedProxies`) and reads `Provisioning:AutoRegisterAccountName`; its `appsettings.Development.json` turns on development anonymous access, insecure transport and auto-registration for `MedinillaTest-Core`.

The monolith's `Serilog` section overrides the default `Console` sink so logs whose `SourceContext` starts with `Medinilla.Transport.Webhooks` are excluded, and adds a `Webhooks` sink that sends them to `logs/webhooks-<date>.log` instead, relative to the working directory: one file per day, 14 kept, `Information` and above. All other logs go to the console. A failed webhook delivery logs one `Warning` line with the status or error message and no stack trace. In the monolith Docker image the working directory is `/app`, so these files are under `/app/logs` inside the container and do not appear in `docker logs`.

## Logging

All hosts register the shared `Medinilla.Logging` setup in `Program.cs` with
`AddMedinillaLogging(configuration, environment, appName)`. `WithLoggingDefaults`
layers the embedded `logging.json` resource under the host configuration, so host
`appsettings.json` and environment variables override it key by key. It provides `Console`
and `Loki` sinks, `Enrich: [ "FromLogContext" ]`, and these levels:

- Default `Debug`
- `Microsoft`, `Microsoft.AspNetCore`, `Microsoft.EntityFrameworkCore` and `System.Net.Http.HttpClient` at `Warning`
- `Microsoft.EntityFrameworkCore.Database.Command` at `Error`
- `Microsoft.Hosting.Lifetime` at `Information`

The defaults live in
`src/Core/Medinilla.Logging/logging.json`, which is embedded in the binaries: editing it requires
a rebuild and redeploy.

A host extends or overrides the defaults in its own `appsettings.json` or environment variables.
Sinks are keyed by name, not listed (`Serilog:WriteTo:Console`, `:Loki`, `:File`, `:Webhooks`), so a host
can override a sink or add another without depending on its position; a sink cannot be removed.
JSON arrays merge by position, so a later element overrides the default at the same index. For
example, this adds a `File` sink while keeping the default `Console` and `Loki` sinks and changes only the
default level:

```json
{
  "Serilog": {
    "MinimumLevel": { "Default": "Information" },
    "WriteTo": {
      "File": { "Name": "File", "Args": { "path": "logs/app-.log" } }
    }
  }
}
```

After merging, the effective configuration per host is:

| Host | Effective sinks | Effective levels |
| --- | --- | --- |
| `Medinilla.Core.WebApi` | Default `Console` and `Loki` | Default `Debug`; shared overrides unchanged |
| `Medinilla.Core.Service` | Default `Console` and `Loki` | Default `Debug`; shared overrides unchanged |
| `Medinilla.Monolith` | Default `Loki`; `Console` overridden to exclude `Medinilla.Transport.Webhooks`, plus `Webhooks` writing daily `logs/webhooks-<date>.log` (`Information` and above, 14 kept) | Default `Debug`; shared overrides unchanged; `Medinilla.Transport.Webhooks` logs excluded from `Console` |
| `Medinilla.Webhooks.Service` | Default `Console` and `Loki`, plus `File` writing daily `logs/webhooks-<date>.log` (`Information` and above, 14 kept) | Default `Information`; shared overrides unchanged |

The `Loki` sink sends to `http://localhost:3101`. Change it for every host in `logging.json`, or for one
host with `Serilog:WriteTo:Loki:Args:uri` (env `Serilog__WriteTo__Loki__Args__uri`); other sink
arguments, such as `tenant`, work the same way. `AddMedinillaLogging` fills in the labels `app`
(`Medinilla.Core.Service`, `Medinilla.WebApi`, `Medinilla.Monolith` or
`Medinilla.Webhooks.Service`) and `env` (lower-case hosting environment name). Loki receives all
entries at the host's global minimum levels, including the monolith's webhook logs. If Loki is
unreachable, the other sinks keep working.

## Redis

`RedisTransportOptions` (`Medinilla.Transport.Redis/RedisTransportOptions.cs`) is passed by the host:

| Property | Default | Purpose |
| --- | --- | --- |
| `Uri` | `localhost:6379` | Redis endpoint |
| `WorkQueue` | `medinilla.core.request` | Work queue list consumed by the core |
| `Events.Stream` | `medinilla:{webhooks}:events` | Event stream |
| `Events.PayloadField` | `payload` | Stream entry payload field |
| `Events.ConsumerGroup` | `medinilla.webhooks` | Event consumer group |
| `Events.ConsumerName` | `null` | Unique consumer name per process when unset |
| `CredentialTtl` | 10 minutes | Redis credential cache TTL; the core host binds `Redis:CredentialTtl` |
| `CredentialRequestTimeout` | 3 seconds | Gateway wait for a credential reply from Core; not bound from host configuration |

There is no embedded Redis settings file; hosts pass values through `AddRedisTransport(o => ...)`; see [Transport](./transport.md). The Redis client uses StackExchange.Redis's default `AbortOnConnectFail = true`, and the distributed compose stack orders startup after a Redis healthcheck; see [Containers](../../docker/README.md).

## DI — Gateway host

`src/Services/Medinilla.Core.WebApi/HostComposition.cs`

```csharp
services.AddOcppWebSocketGateway(configuration, environment);
services.AddRedisTransport(o =>
{
    o.Uri = configuration["Redis:Uri"] ?? o.Uri;
    o.WorkQueue = configuration["Comms:RequestQueue"] ?? o.WorkQueue;
}).ForGateway();
services.AddRedisDeliveryWorker();
services.AddOcppJSequencing();
```

`AddOcppJSequencing()` registers the transient `IOcppMessageQueue` (`OcppJMessageQueue`) used by `ChargerSocket`, registers `TimeProvider.System` when no `TimeProvider` is registered, and binds `Ocpp:Sequencing` when an `IConfiguration` is registered. A gateway host without it cannot resolve `ChargerSocket`: it fails at startup only if the container validates on build, otherwise the first connection that resolves the socket fails. `Program.cs` also calls `app.UseWebSockets()` and `app.MapOcppWebSocketGateway()`.

## DI — Core host

`src/Services/Medinilla.Core.Service/HostComposition.cs`

```csharp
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
    if (TimeSpan.TryParse(configuration["Redis:CredentialTtl"], CultureInfo.InvariantCulture, out var credentialTtl))
    {
        o.CredentialTtl = credentialTtl;
    }
    o.Events.Stream = configuration["Webhooks:EventsStream"] ?? o.Events.Stream;
    o.Events.PayloadField = configuration["Webhooks:PayloadField"] ?? o.Events.PayloadField;
}).ForCore().ForEventPublisher();
services.AddGrpcAdapter();
services.AddRedisWorkQueueWorker();
```

`Program.cs` also calls `app.MapGrpcAdapter()`.

## DI — Webhooks host and Monolith

`src/Services/Medinilla.Webhooks.Service/HostComposition.cs` registers `AddWebhooks(...)`, `AddRedisTransport(...).ForEventConsumer()`, and `AddWebhookDeliveryWorker()`.

`src/Services/Medinilla.Monolith/HostComposition.cs` registers `AddMedinillaCore(...)`, `AddOcpp201()`, `AddOcpp16()`, `AddOcppWebSocketGateway(configuration, environment)`, `AddWebhooks(...)`, `AddGrpcAdapter()`, `AddInProcessTransport()`, `AddWebhookDeliveryWorker()`, and `AddOcppJSequencing()`. It also replaces `IChargerCredentialNotifier` with `GatewayChargerCredentialNotifier`. `Program.cs` maps both the WebSocket gateway and gRPC adapter. The in-process transport runs no work-queue worker; its ingress calls the keyed router directly, its transport calls `IChargerConnections` directly, and each `ChargerSocket` owns a transient `IOcppMessageQueue` with its own sweep timer.

## Extension methods

| Component | Extensions |
| --- | --- |
| `Medinilla.Core.Abstractions` | `AddOcppJson()` (called by `AddMedinillaCore`) |
| `Medinilla.Core` | `AddMedinillaCore(Action<MedinillaCoreOptions>?)`, `AddOcppProtocol(OcppProtocolProfile)` |
| `Medinilla.Core.Ocpp201` | `AddOcpp201()` |
| `Medinilla.Core.Ocpp16` | `AddOcpp16()` |
| `Medinilla.Logging` | `WithLoggingDefaults(IConfiguration, IHostEnvironment, string appName)`, `AddMedinillaLogging(IConfiguration, IHostEnvironment, string appName)` |
| `Medinilla.Gateway` | `AddOcppWebSocketGateway(IConfiguration, IHostEnvironment?)`, `AddOcppWebSocketGateway(Action<GatewayOptions>?)`, `MapOcppWebSocketGateway(pattern)`, `UseOcppGatewayForwardedHeaders()` |
| `Medinilla.Sequencing` | `AddOcppJSequencing(Action<OcppJSequencingOptions>?)` |
| `Medinilla.Transport.Redis` | `AddRedisTransport(Action<RedisTransportOptions>?)` → `.ForGateway()` / `.ForCore()` / `.ForEventPublisher()` / `.ForEventConsumer()`, `AddRedisWorkQueueWorker()`, `AddRedisDeliveryWorker()` |
| `Medinilla.Transport.InProcess` | `AddInProcessTransport()` |
| `Medinilla.Transport.Webhooks` | `AddWebhooks(Action<WebhookOptions>)`, `AddWebhookDeliveryWorker()` |
| `Medinilla.Adapters.Grpc` | `AddGrpcAdapter()`, `MapGrpcAdapter()` |

Registration methods do not start background work themselves; hosted services start with the host. `ForGateway()` registers `GatewayRouteKeeper` and `RedisCredentialDisconnectSubscriber` as hosted services, and each `ChargerSocket` runs its queue sweep timer. `AddOcppJSequencing()` registers the transient `IOcppMessageQueue`, registers `TimeProvider.System` when no `TimeProvider` is registered, binds `Ocpp:Sequencing` when an `IConfiguration` is registered, and registers no hosted service. See [Components](./components.md).

## Development settings

The hosts built with `WebApplication.CreateBuilder` (`Medinilla.Core.WebApi`, `Medinilla.Core.Service`
and `Medinilla.Monolith`) load `appsettings.json` followed by `appsettings.{Environment}.json`. The
webhooks worker (`Host.CreateApplicationBuilder`) loads `Medinilla.Webhooks.Service/appsettings.json`
followed by its `appsettings.{Environment}.json`; its `appsettings.Development.json` is empty.
Base
`appsettings.json` files keep the strict defaults. Development-only switches live in
`appsettings.Development.json`:

| File | Settings |
| --- | --- |
| `Medinilla.Core.WebApi/appsettings.Development.json` | `Gateway:AllowAnonymous = true`, `Gateway:AllowInsecureTransport = true` |
| `Medinilla.Core.Service/appsettings.Development.json` | `Provisioning:AutoRegisterAccountName = "MedinillaTest-Core"` |
| `Medinilla.Monolith/appsettings.Development.json` | `Gateway:AllowAnonymous = true`, `Gateway:AllowInsecureTransport = true`, `Provisioning:AutoRegisterAccountName = "MedinillaTest-Core"` |

`Gateway:AllowAnonymous`, `Gateway:AllowInsecureTransport` and
`Provisioning:AutoRegisterAccountName` make a host refuse to start outside `Development`. Auto-
registration only applies to a charger that got past the gateway, so it needs `Gateway:AllowAnonymous`
as well; see [Charger Authentication](./charger-authentication.md#development-settings-and-auto-registration).

## Scaling

| Change | Effect |
| --- | --- |
| Add a WebApi replica | New instance ID and delivery channel, no config change; each replica runs its own delivery worker, owns the routes for its sockets, and keeps one sequencing queue per socket in memory |
| Add a Core.Service replica | Competes for the work queue; each message goes to one consumer; Redis route and routing state is shared |
| Restart a WebApi replica | New instance ID and delivery channel; its in-memory per-socket queues and route keeper state are lost with its sockets; stale charger route entries expire after 90 seconds and routing entries after 1 hour |
| Scale the Monolith | It is single-replica with in-memory state; use the split hosts (`Medinilla.Core.WebApi`, `Medinilla.Core.Service`, `Medinilla.Webhooks.Service`) with Redis for more than one replica |
