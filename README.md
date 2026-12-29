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
| Notify Report | |
| Security Event Notification | |

Supported OCPP 1.6 messages from charger to CSMS:

| Charger to CSMS |
| --- |
| Boot Notification |
| Heartbeat |
| Status Notification |
| Data Transfer |

For per-message and per-use-case coverage, see [`docs/ocpp-coverage.md`](docs/ocpp-coverage.md).

## Architecture

The libraries live in `src/Core`, and the hosts that compose them live in `src/Services`.

| Component | Responsibility |
| --- | --- |
| `Medinilla.Core` | Protocol-free kernel: domain model, persistence context, shared services and call router |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 protocol module: DTOs, actions, commands and module models/services |
| `Medinilla.Core.Ocpp16` | OCPP 1.6 protocol module: DTOs, actions and profile |
| `Medinilla.Persistence` | EF migrations and design-time factory |
| `Medinilla.Gateway` | WebSocket endpoint for charging stations |
| `Medinilla.Adapters.Grpc` | gRPC API for commands and queries |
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
- PostgreSQL
- Redis (distributed setup only)

`src/dev/docker-compose.yml` starts both for local development:

```bash
docker compose -f src/dev/docker-compose.yml up -d
```

### Database

Apply the migrations. By default this uses the credentials from the dev compose file. Set `MEDINILLA_CONNECTION_STRING` to target another database.

```bash
cd src
dotnet tool restore
./migrate.sh apply
```

### Run the monolith

```bash
dotnet run --project src/Services/Medinilla.Monolith
```

Charging stations connect to `ws://localhost:5033/ws/{chargerId}` and negotiate the OCPP version with the `Sec-WebSocket-Protocol` header. Offer `ocpp2.0.1` for an OCPP 2.0.1 charger or `ocpp1.6` for an OCPP 1.6 charger. The gateway picks the first enabled subprotocol the charger offered; if none matches or none is offered, the handshake completes without a subprotocol and the server closes the socket with `ProtocolError`. The gRPC API listens on port 5005.

### Run the distributed services

| Service | Project | Port |
| --- | --- | --- |
| Gateway | `src/Services/Medinilla.Core.WebApi` | 5033 (WebSocket) |
| Core | `src/Services/Medinilla.Core.Service` | 5005 (gRPC) |
| Webhooks | `src/Services/Medinilla.Webhooks.Service` | none |

### Run with Docker

```bash
docker compose -f docker/monolith/compose.yaml up --build
```

The stack applies migrations on startup. See [`docker/README.md`](docker/README.md) for the distributed stack and configuration.

## Testing

```bash
cd src
dotnet test
```

The Redis-backed tests run only when `MEDINILLA_REDIS_TEST_URI` is set, for example `MEDINILLA_REDIS_TEST_URI=localhost:6379`.

## Documentation

- [Components](docs/documentation/components.md): components, entry points and host compositions
- [Message queueing](docs/documentation/index.md): how traffic flows between gateway, core and webhooks
- [Configuration](docs/documentation/configuration.md): settings for each host
- [Containers](docker/README.md): Docker images and compose stacks

## Compatibility

Tested against these charging station emulators:

- [Charge Point Simulator via OCPP 2.0.1](https://github.com/extrawest/Charge-Point-Simulator-via-OCPP-2.0.1)
- [EVLab](https://evlab.i4b.pl/)
- [EVerest](https://github.com/everest)

## License

Licensed under the [Apache License 2.0](LICENSE).
