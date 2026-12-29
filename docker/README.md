# Containers

- `dockerfiles/` — image definitions (build context is `src/`).
- `monolith/` — single-replica stack without Redis.
- `distributed/` — split gateway/core/webhooks stack on Redis.

## Run

From the repo root:

```bash
docker compose -f docker/monolith/compose.yaml up --build
docker compose -f docker/distributed/compose.yaml up --build
```

Each folder has a `.env.example`; copy it to `.env` in the same folder to override defaults; Compose picks it up automatically. Both stacks also work without an env file using dev defaults.

## Ports

- WebSocket gateway: 5033
- gRPC: 5005
- Postgres: 5434 (not the dev 5432)
- Redis (distributed only): 6380

Both stacks publish the same 5033/5005 host ports, so run one at a time.

Migrations run automatically via the `migrate` one-shot service before the app services start.

## Chargers

Both stacks are for local use. They accept plain `ws://`, because they have no TLS, but every charger needs a password. Create an account and the charger first with `CreateAccount` and `CreateCharger` on the gRPC API, then connect with HTTP Basic. See [Charger Authentication](../docs/documentation/charger-authentication.md).

The gRPC API has no authentication, returns charger passwords, and is published on every network interface of the host. Do not expose port 5005 to an untrusted network.

The images themselves run as `Production` and refuse plain `ws://`. Behind a proxy that terminates TLS, set `Gateway__TrustedProxies__0` to the proxy's address.

## Data

No seed data is loaded. `src/dev/seed.sql` is a destructive wipe-and-reseed script for the dev database and is not run here.

See [`docs/documentation/components.md`](../docs/documentation/components.md) for the component layout.
