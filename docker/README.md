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

Each stack folder has a `.env.example`; copy it to `.env` in the same folder to override defaults; Compose picks it up automatically. Both stacks also work without an env file using dev defaults. The monolith stack runs `postgres`, `migrate` and `monolith`; the distributed stack runs `postgres`, `redis`, `migrate`, `core`, `gateway` and `webhooks`.

Both stacks configure one webhook subscription that posts to `WEBHOOK_URL` (default `http://host.docker.internal:9977/api/v1/webhooks/medinilla`), signed with `WEBHOOK_SECRET` (default `dev-secret`), for `connector.status`, `transaction.started`, `transaction.ended` and `charger.registration.completed` (see [Webhooks Service](../src/Services/Medinilla.Webhooks.Service/README.md)).

## Ports

- WebSocket gateway: 5033
- gRPC: 5005
- Postgres: 5434 (not the dev 5432)
- Redis (distributed only): 6380

Override host ports with `GATEWAY_PORT`, `GRPC_PORT` and `POSTGRES_HOST_PORT`, plus `REDIS_HOST_PORT` for the distributed stack. By default both stacks publish the same 5434/5033/5005 host ports, so run one at a time. Postgres user, password and database default to `medinilla`; override them with `POSTGRES_USER`, `POSTGRES_PASSWORD` and `POSTGRES_DB` (the connection strings use the same values).

Migrations run automatically via the `migrate` one-shot service. In the monolith stack, `monolith` waits for `migrate` to complete. In the distributed stack, `core` waits for `migrate`, while `gateway` and `webhooks` wait only for Redis and can start before migrations finish.

## Chargers

Both stacks are for local use. They set the gateway host to `Development` and enable plain `ws://` (`Gateway__AllowInsecureTransport=true`), because they have no TLS, but `Gateway__AllowAnonymous` is `false` and every charger needs a password. OCPP 2.0.1 and OCPP 1.6J chargers connect to `ws://localhost:5033/ws/{clientIdentifier}` and negotiate the version with `Sec-WebSocket-Protocol`; see [Gateway](../docs/documentation/gateway.md#subprotocol-choice). Create an account and the charger first with `CreateAccount` and `CreateCharger` on the gRPC API, then connect with HTTP Basic. See [Charger Authentication](../docs/documentation/charger-authentication.md).

The gRPC API has no authentication, returns charger passwords, and is published on every network interface of the host. Do not expose port 5005 to an untrusted network.

Without those Development and insecure-transport overrides, the gateway host runs as `Production` and refuses plain `ws://`. Behind a proxy that terminates TLS, add `Gateway__TrustedProxies__0` to the service's `environment` in the compose file (or a Compose override) with the proxy's address (an IP address or CIDR network); setting it only in `.env` has no effect because Compose forwards only variables listed in the compose file. See [Trusted proxies and TLS](../docs/documentation/charger-authentication.md#trusted-proxies-and-tls).

## Data

No seed data is loaded. `src/dev/seed.sql` is a destructive wipe-and-reseed script for the dev database and is not run here. Each stack stores Postgres data in its own `medinilla-pgdata` volume, named by Docker with the Compose project prefix (`medinilla-monolith_medinilla-pgdata` or `medinilla-distributed_medinilla-pgdata`); the distributed stack also stores Redis data in `medinilla-distributed_medinilla-redisdata`.

## Logs

The monolith sends logs whose source context starts with `Medinilla.Transport.Webhooks` only to `logs/webhooks-<date>.log`, relative to the working directory: one file per day, 14 kept, `Information` and above. Everything else goes to the console. In the monolith image the working directory is `/app`, so the file is `/app/logs/webhooks-<date>.log` inside the container; `docker logs` does not show it and it is not on a volume.

The distributed `webhooks` service logs to its own console. In both the monolith and `Medinilla.Webhooks.Service`, `System.Net.Http.HttpClient` logs only `Warning` and above. A failed webhook delivery is one `Warning` line without a stack trace.

See [`docs/documentation/components.md`](../docs/documentation/components.md) for the component layout.
