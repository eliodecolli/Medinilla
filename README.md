<p align="center">
  <img src="/src/third_party/medinilla-logo.png" alt="">
</p>
<br>

# Medinilla
![DOTNET CI](https://github.com/eliodecolli/Medinilla/actions/workflows/dotnet.yml/badge.svg)

Medinilla is a CSMS backend for OCPP 2.0.1, built on ASP.NET Core. Chargers connect over WebSockets and Medinilla talks OCPP back to them, remembers what they said in Postgres, lets you boss them around over gRPC, and tattles to your other systems through signed webhooks. Run it as one process, or as three services held together with Redis: same libraries, different `Program.cs`. Pick whichever matches your appetite for moving parts.

Currently implemented OCPP messages:
- Boot Notification
- Heartbeat
- Security Event Notification
- Authorize
- Status Notification
- Transaction Event
- Notify Report
- Set Variables
- Get Variables
- Get Base Report
- Request Start Transaction
- Request Stop Transaction

For a rough per-message and per-use-case coverage breakdown see [`docs/ocpp-coverage.md`](docs/ocpp-coverage.md).

## Running it

- **Monolith:** `dotnet run --project src/Services/Medinilla.Monolith`. WebSocket on port 5033, gRPC on port 5005; needs Postgres, not Redis.
- **Distributed:** `src/Services/Medinilla.Core.WebApi` (WebSocket, port 5033), `src/Services/Medinilla.Core.Service` (core and gRPC, port 5005), and `src/Services/Medinilla.Webhooks.Service` (webhooks). They need Postgres and Redis.
- **Containers:** `docker compose -f docker/monolith/compose.yaml up --build`; see [`docker/README.md`](docker/README.md) for both stacks.

## Documentation

- [`docs/documentation/components.md`](docs/documentation/components.md)
- [`docs/documentation/index.md`](docs/documentation/index.md)
- [`docker/README.md`](docker/README.md)

## Work overview
Actions have been implemented using the following Charging Station emulators:
1. https://github.com/extrawest/Charge-Point-Simulator-via-OCPP-2.0.1
2. https://evlab.i4b.pl/
3. [EVerest](https://github.com/everest)
