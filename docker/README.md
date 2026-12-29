# Containers

- `dockerfiles/` — image definitions (build context is `src/`).
- `monolith/` — single-replica stack without Redis.
- `distributed/` — split gateway/core/webhooks stack on Redis.
- `observability/` — Loki config and Grafana data-source provisioning for the `observability` profile.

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
- Loki (`observability` profile): 3101
- Grafana (`observability` profile): 3000

Override host ports with `GATEWAY_PORT`, `GRPC_PORT` and `POSTGRES_HOST_PORT`, plus `REDIS_HOST_PORT` for the distributed stack and `LOKI_PORT` and `GRAFANA_PORT` for the observability profile. Loki and Grafana are published on `127.0.0.1` only. By default both stacks publish the same 5434/5033/5005 host ports, so run one at a time. Postgres user, password and database default to `medinilla`; override them with `POSTGRES_USER`, `POSTGRES_PASSWORD` and `POSTGRES_DB` (the connection strings use the same values).

Migrations run automatically via the `migrate` one-shot service. In the monolith stack, `monolith` waits for `migrate` to complete. In the distributed stack, `core` waits for `migrate`, while `gateway` and `webhooks` wait only for Redis and can start before migrations finish.

## Chargers

Both stacks are for local use. They set the gateway host to `Development` and enable plain `ws://` (`Gateway__AllowInsecureTransport=true`), because they have no TLS, but `Gateway__AllowAnonymous` is `false` and every charger needs a password. OCPP 2.0.1 and OCPP 1.6J chargers connect to `ws://localhost:5033/ws/{clientIdentifier}` and negotiate the version with `Sec-WebSocket-Protocol`; see [Gateway](../docs/documentation/gateway.md#subprotocol-choice). Create an account and the charger first with `CreateAccount` and `CreateCharger` on the gRPC API, then connect with HTTP Basic. See [Charger Authentication](../docs/documentation/charger-authentication.md).

The gRPC API has no authentication, returns charger passwords, and is published on every network interface of the host. Do not expose port 5005 to an untrusted network.

Without those Development and insecure-transport overrides, the gateway host runs as `Production` and refuses plain `ws://`. Behind a proxy that terminates TLS, add `Gateway__TrustedProxies__0` to the service's `environment` in the compose file (or a Compose override) with the proxy's address (an IP address or CIDR network); setting it only in `.env` has no effect because Compose forwards only variables listed in the compose file. See [Trusted proxies and TLS](../docs/documentation/charger-authentication.md#trusted-proxies-and-tls).

## Data

No seed data is loaded. `src/dev/seed.sql` is a destructive wipe-and-reseed script for the dev database and is not run here. Each stack stores Postgres data in its own `medinilla-pgdata` volume, named by Docker with the Compose project prefix (`medinilla-monolith_medinilla-pgdata` or `medinilla-distributed_medinilla-pgdata`); the distributed stack also stores Redis data in `medinilla-distributed_medinilla-redisdata`. With the observability profile, Loki data is stored in each stack's `medinilla-lokidata` volume.

## Logs

The monolith and `webhooks` images create a writable `logs` folder at `/app/logs`. The monolith writes logs whose source context starts with `Medinilla.Transport.Webhooks` to `logs/webhooks-<date>.log` (not its console), relative to its working directory `/app`: one file per day, 14 kept, `Information` and above; everything else goes to the console. The distributed `webhooks` service writes to both its console and `logs/webhooks-<date>.log` (same rollover and retention, `Information` and above); `core` and `gateway` log to the console. In the monolith and `Medinilla.Webhooks.Service`, `System.Net.Http.HttpClient` logs only `Warning` and above, so a failed webhook delivery is one `Warning` line without a stack trace. Log files live inside the container, are not on a volume, and are lost when the container is recreated.

All hosts use the shared `Medinilla.Logging` setup. Loki shipping is off unless `Loki:Uri` (env `Loki__Uri`) is set to a non-blank value; `Loki:Tenant` (env `Loki__Tenant`) optionally sets the tenant header. Both compose files pass `Loki__Uri: ${LOKI_URI:-}` to the app services. When enabled, logs carry the labels `app` (`Medinilla.Core.Service`, `Medinilla.WebApi`, `Medinilla.Monolith` or `Medinilla.Webhooks.Service`) and `env` (lower-case hosting environment, such as `development` or `production`), and Loki receives everything at the host's global minimum levels, including the monolith's webhook logs.

The `observability` profile adds Loki and Grafana, with the Loki data source provisioned and Grafana allowing anonymous access with the `Admin` role:

```bash
LOKI_URI=http://loki:3100 docker compose -f docker/monolith/compose.yaml --profile observability up --build
```

`LOKI_URI=http://loki:3100` turns shipping on for the stack; the profile alone does not. From a host `dotnet run`, use `Loki__Uri=http://localhost:3101` to reach Loki through its published loopback port; Grafana is at `http://localhost:3000`. Both `.env.example` files list `LOKI_URI`, `LOKI_PORT` and `GRAFANA_PORT` commented out.

See [`docs/documentation/components.md`](../docs/documentation/components.md) for the component layout.
