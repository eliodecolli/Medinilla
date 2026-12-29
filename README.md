<p align="center">
  <img src="/src/third_party/medinilla-logo.png" alt="Medinilla">
</p>

# Medinilla

![DOTNET CI](https://github.com/eliodecolli/Medinilla/actions/workflows/dotnet.yml/badge.svg)

Medinilla is a modular platform for building EV charging solutions, written in ASP.NET Core.

It covers the charger-facing side of a CSMS, so the rest of your product never has to speak OCPP. Your services send commands to chargers through a gRPC API and are notified of charger activity through signed webhooks.

The components run together in a single process, or as separate services connected through Redis when you need to scale.

## Features

Supported OCPP 2.0.1 messages:

| Charger to CSMS | CSMS to charger |
| --- | --- |
| Boot Notification | Set Variables |
| Heartbeat | Get Variables |
| Status Notification | Get Base Report |
| Authorize | Request Start Transaction |
| Transaction Event | Request Stop Transaction |
| Notify Report | Reset |
| Security Event Notification | |

Supported OCPP 1.6J messages:

| Charger to CSMS | CSMS to charger |
| --- | --- |
| Boot Notification | Change Availability |
| Heartbeat | Change Configuration |
| Authorize | Clear Cache |
| Start Transaction | Get Configuration |
| Meter Values | Remote Start Transaction |
| Stop Transaction | Remote Stop Transaction |
| Status Notification | Reset |
| Data Transfer | Unlock Connector |

For per-message and per-use-case coverage, see [OCPP 2.0.1 coverage](docs/ocpp-coverage.md) and
[OCPP 1.6 coverage](docs/ocpp-1.6-coverage.md).

## Architecture

The libraries live in `src/Core`, and the hosts that compose them live in `src/Services`.

| Component | Responsibility |
| --- | --- |
| `Medinilla.Core.Abstractions` | Kernel contracts: OCPP-J framing, transport, routing, sequencing and credential interfaces, event protos |
| `Medinilla.Core` | Protocol-free kernel: domain model, persistence context, shared services and call router |
| `Medinilla.Logging` | Shared Serilog defaults (`logging.json`): console and Loki sinks, levels |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 protocol module: DTOs, actions, commands and module models/services |
| `Medinilla.Core.Ocpp16` | OCPP 1.6 protocol module: DTOs, actions, commands, configuration and module services |
| `Medinilla.Persistence` | EF migrations and design-time factory |
| `Medinilla.Gateway` | WebSocket endpoint for charging stations |
| `Medinilla.Sequencing` | Per-socket OCPP-J call queue for the gateway |
| `Medinilla.Adapters.Grpc` | gRPC API for commands, queries and provisioning |
| `Medinilla.Adapters.Grpc.Contracts` | gRPC protos |
| `Medinilla.Transport.Redis` | Connects gateway, core and webhooks across processes |
| `Medinilla.Transport.InProcess` | Connects the same parts inside one process |
| `Medinilla.Transport.Webhooks` | Signed webhook delivery |

See [`docs/documentation/architecture.md`](docs/documentation/architecture.md#kernel-and-modules) for the
kernel and module structure, dependency rules and keyed protocol registration.

There are two ways to deploy it:

- **Monolith** (`Medinilla.Monolith`): everything in one process, with no Redis. It runs as a single replica.
- **Distributed**: the gateway (`Medinilla.Core.WebApi`), core (`Medinilla.Core.Service`) and webhooks (`Medinilla.Webhooks.Service`) run as separate services over Redis, and each can be scaled on its own.

See [`docs/documentation/components.md`](docs/documentation/components.md) for entry points and host compositions.

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- PostgreSQL 15 or later (a unique index uses `NULLS NOT DISTINCT`)
- Redis (distributed setup only)

`src/dev/docker-compose.yml` starts Postgres, Redis, Loki (`http://localhost:3101`, where hosts send their logs by default) and Grafana (`http://localhost:3000`, no login, Loki already set up) for local development:

```bash
docker compose -f src/dev/docker-compose.yml up -d
```

### Database

From the repository root, apply the migrations. By default this uses the credentials from the dev compose file. Set `MEDINILLA_CONNECTION_STRING` to target another database.

```bash
cd src
dotnet tool restore
bash migrate.sh apply
```

### Run the monolith

From the repository root:

```bash
dotnet run --project src/Services/Medinilla.Monolith
```

Charging stations connect to `ws://localhost:5033/ws/{clientIdentifier}` and negotiate the OCPP version with the `Sec-WebSocket-Protocol` header. Offer `ocpp2.0.1` for an OCPP 2.0.1 charger or `ocpp1.6` for an OCPP 1.6J charger. The gateway picks the first configured subprotocol the charger offered, in preference order (`ocpp2.0.1`, then `ocpp1.6`); if none matches or none is offered, the handshake completes without a subprotocol and the server closes the socket with `ProtocolError` before creating a session. The gRPC API listens on port 5005.

By default, chargers authenticate with HTTP Basic: the username is the charger identifier in the URL and the password is the one returned when the charger was provisioned. `dotnet run` starts in the `Development` environment (`Properties/launchSettings.json`), where `appsettings.Development.json` enables plain `ws://`, anonymous connections and auto-registration for local runs; for auto-registration to create stations, seed the development account once with `bash src/dev/seed.sh` (it wipes the dev application tables). Production keeps the strict base settings: provision accounts and chargers through the `ProvisioningService` gRPC API, which has no authentication itself and must stay on a private network, and configure `Gateway:TrustedProxies` when TLS is terminated by a reverse proxy. See [Charger Authentication](docs/documentation/charger-authentication.md).

### Run the distributed services

| Service | Project | Port |
| --- | --- | --- |
| Gateway | `src/Services/Medinilla.Core.WebApi` | 5033 (WebSocket) |
| Core | `src/Services/Medinilla.Core.Service` | 5005 (gRPC) |
| Webhooks | `src/Services/Medinilla.Webhooks.Service` | none |

Start Postgres and Redis, apply the migrations, then run each process in its own terminal from the repository root:

```bash
dotnet run --project src/Services/Medinilla.Core.Service
dotnet run --project src/Services/Medinilla.Core.WebApi
dotnet run --project src/Services/Medinilla.Webhooks.Service
```

`dotnet run` uses the `Development` environment through each project's `Properties/launchSettings.json`. Running a built or published binary directly defaults to `Production`. Redis defaults to `localhost:6379`.

### Run with Docker

From the repository root:

```bash
docker compose -f docker/monolith/compose.yaml up --build
```

The stack applies migrations on startup. See [`docker/README.md`](docker/README.md) for the distributed stack and configuration.

### Logging

All hosts use the shared `Medinilla.Logging` Serilog setup, whose embedded defaults (`src/Core/Medinilla.Logging/logging.json`) log to the console at `Debug` and set `Microsoft`, `Microsoft.AspNetCore`, EF Core and `System.Net.Http.HttpClient` to `Warning`, `Microsoft.EntityFrameworkCore.Database.Command` to `Error`, and `Microsoft.Hosting.Lifetime` to `Information`; host settings and environment variables override them key by key (see [Configuration](docs/documentation/configuration.md#logging)). The gateway and Core service use the defaults unchanged. The monolith replaces the console sink so `Medinilla.Transport.Webhooks` logs go to `logs/webhooks-<date>.log` (one file per day, 14 kept, `Information` and above) instead of its console; everything else goes to the console. The Webhooks service sets its default level to `Information` and adds `logs/webhooks-<date>.log` (same rollover and retention, `Information` and above), so it logs to both the console and the file.

Loki is a regular sink in the same `WriteTo` section (`Serilog:WriteTo:Loki`), sending to `http://localhost:3101` by default; to change the address, edit its `uri` in `logging.json` or override it per host. Logs carry the labels `app` (the host) and `env` (lower-case hosting environment), and Loki receives all logs, including the monolith's webhook logs, at the host's global minimum levels. [`docker/README.md`](docker/README.md) describes the `observability` profile, which runs Loki and Grafana.

## Testing

From the repository root:

```bash
cd src
dotnet test
```

The Redis-backed tests run only when `MEDINILLA_REDIS_TEST_URI` is set, for example `MEDINILLA_REDIS_TEST_URI=localhost:6379`. The PostgreSQL tests run only when `MEDINILLA_POSTGRES_TEST_URI` is set to a connection string for a server where the tests can create and drop databases, for example `Host=localhost;Port=5432;Database=postgres;Username=medinilla;Password=medinilla`. Both variables are required in CI.

## Documentation

- [Components](docs/documentation/components.md): components, entry points and host compositions
- [Message queueing](docs/documentation/index.md): how traffic flows between gateway, core and webhooks
- [Configuration](docs/documentation/configuration.md): settings for each host
- [Charger Authentication](docs/documentation/charger-authentication.md): provisioning, authentication, trusted proxies and credential cache
- [Containers](docker/README.md): Docker images and compose stacks

## Compatibility

Tested against these charging station emulators:

- [Charge Point Simulator via OCPP 2.0.1](https://github.com/extrawest/Charge-Point-Simulator-via-OCPP-2.0.1)
- [EVLab](https://evlab.i4b.pl/)
- [EVerest](https://github.com/everest)

## License

Licensed under the [Apache License 2.0](LICENSE).
