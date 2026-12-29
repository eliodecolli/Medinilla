---
title: Charger Authentication
description: Charger provisioning, HTTP Basic authentication, credential cache and failure modes.
sidebar_position: 9
---

# Charger Authentication

Only known chargers with a current password can connect. The check runs at the gateway before the
WebSocket upgrade. It applies to OCPP 2.0.1 and OCPP 1.6 alike.

## Provisioning over gRPC

`Medinilla.Adapters.Grpc/Services/ProvisioningGrpc.cs` exposes `ProvisioningService` on the core and
monolith hosts (gRPC port 5005):

| Call | Request | Response |
| --- | --- | --- |
| `CreateAccount` | `name` | `account_id` (GUID) |
| `CreateCharger` | `account_id`, `client_identifier`, password input | `id`, `client_identifier`, `account_id`, `password_hex`, `password_text`, `version`, `propagated` |
| `SetChargerPassword` | `client_identifier`, password input | `password_hex`, `password_text`, `version`, `propagated` |
| `RevokeChargerCredential` | `client_identifier` | `version`, `propagated` |

**The gRPC API has no authentication of its own.** `CreateCharger` and `SetChargerPassword` return the
password in plain form, so keep the gRPC endpoint on a private network or behind an authenticating
proxy.
The monolith and the container images listen on every network interface on port 5005, so block it with a
firewall where the host is reachable from outside.

### Password input

A request supplies either `password_hex` or `password_text`, never both:

- `password_hex` is hexadecimal bytes. The password is handled as bytes end to end, because OCPP 1.6
  keys are not necessarily UTF-8 text.
- `password_text` is encoded as UTF-8.
- With neither, the server generates one. `format = TEXT_40` generates 40 typeable characters
  (`PasswordFormat`); `format = HEX_KEY_BYTES` (the default) generates 20 random bytes.

Accepted length is 16 to 40 bytes; anything else is `INVALID_ARGUMENT`. The response always contains
lower-case `password_hex` and contains `password_text` only when the password was supplied or
generated as text. The plain password is returned once and is never stored or logged; only a salted
PBKDF2-SHA256 hash (16-byte salt, 32-byte output, 100,000 iterations) is stored. Comparison uses
`CryptographicOperations.FixedTimeEquals`.

`client_identifier` and account names are 1 to 48 characters without `:`, `|` or control characters.
`SetChargerPassword` clears a revoked flag; `RevokeChargerCredential` keeps the row, empties the hash
and sets the revoked flag. `Version` starts at 1 and rises by one on every change; it is a
concurrency token, and a conflict is retried up to 5 times and then returns `ABORTED`. No credential
row is deleted, so the version keeps rising.

`CreateCharger` applies the same defaults as a first boot (account settings, tariff, authorization
details, default user) and leaves `ModifiedAt` null, so the first `BootNotification` is still reported
as the first boot. A boot updates the station's vendor and model.

### gRPC status codes

| Condition | `StatusCode` |
| --- | --- |
| Duplicate account name or `client_identifier` | `AlreadyExists` |
| Unknown account or charger | `NotFound` |
| Concurrency conflict after retries | `Aborted` |
| Invalid identity, account ID, password input or length | `InvalidArgument` |
| Unexpected failure | `Internal` (`"Provisioning request failed."`) |

### Propagation result

After the database commit the kernel calls `IChargerCredentialNotifier.ChangedAsync`. If the notifier
fails, the change is still committed and the call returns success with `propagated = false`; the
failure is logged as an error. The old password can keep working until the cache entry expires (see
[Failure modes](#failure-modes)). The database change is never rolled back.

## Gateway authentication flow

`BasicChargerAuthenticator` is the default `IChargerAuthenticator`. `Gateway:AllowAnonymous = true`
replaces it with `AllowAllChargerAuthenticator`; this is allowed only in Development.

1. **TLS check.** The request must be HTTPS (`Request.IsHttps`, which includes a trusted
   `X-Forwarded-Proto`), unless `Gateway:AllowInsecureTransport` is on (Development only). Plain HTTP
   is refused before the password is read.
2. **Basic header.** The header must be `Authorization: Basic ...`. The decoded bytes must start
   with `clientIdentifier + ":"` in UTF-8. The username must equal the identity in the URL; the rest
   is the password as bytes, never converted to text.
3. **Rate limit.** An attempt is counted before the password is checked.
4. **Lookup.** `IChargerCredentialSource` returns the record (`Found`), `Unknown` or `Unavailable`.
5. **Verify.** A matching, non-revoked password is allowed and the credential `Version` is stored on
   the connection. On a mismatch or a revoked record the authenticator asks the source once more with
   `refresh: true` (rate limited per charger) before refusing.

The authenticator never logs the header, the password or the hash.

| Outcome | HTTP status | Body | Notes |
| --- | --- | --- | --- |
| Unknown charger | `404 Not Found` | `Unknown charger.` | Returned only after a well-formed Basic header |
| Missing/malformed header, wrong identity or password, revoked credential | `401 Unauthorized` | `Unauthorized.` | Adds `WWW-Authenticate: Basic realm="ocpp"` |
| Plain HTTP without `Gateway:AllowInsecureTransport` | `403 Forbidden` | `HTTPS is required.` | Checked before the password is read |
| Too many attempts | `429 Too Many Requests` | `Too many authentication attempts.` | |
| Credential source unavailable | `503 Service Unavailable` | `Authentication is unavailable.` | Not reported as 401 or 404 |

The endpoint also returns `400 Bad Request` for a non-WebSocket request or a missing
`clientIdentifier`. Authentication runs before the protocol negotiation; a rejected request never
upgrades. If authentication passes but no offered subprotocol matches `Gateway:Protocols`, the
socket is upgraded and closed with `ProtocolError` (1002) as described in [Gateway](./gateway.md).

### Rate limits

The limiter is in memory, bounded to 10,000 entries, and uses `TimeProvider`:

- 5 attempts per pair of identity and remote address per minute.
- 50 failed attempts per remote address per minute.
- 5 refresh lookups per charger per minute.

An unavailable source cancels its attempt and is not counted as a failure. A successful login clears
the pair limit for that charger and address. IPv4-mapped IPv6 addresses are normalized to IPv4, and
IPv6 addresses are grouped by `/64`.

### Live connections

- **A newer connection replaces the old one.** `ConnectionRegistry.Register` closes the previous socket
  of the same charger with `Superseded by a new connection`.
- **Recheck.** Each authenticated socket checks the credential source right after registering and
  every 5 minutes. A newer `Version` closes the socket with `Credential changed`, a revoked record
  closes it with `Credential revoked`, and a record that is no longer known closes it with
  `Credential no longer exists`. An unavailable source keeps the connection and logs a warning.
  Connections accepted through `AllowAnonymous` have no credential version and are not rechecked.
- **Password change and revoke close live sockets.** After the cache update, Core broadcasts a
  disconnect on Redis (or the monolith notifier closes local sockets directly), and every gateway
  calls `IChargerConnections.CloseAsync` with `Credential changed` or `Credential revoked`. The
  broadcast reaches all gateways, not only the one holding the newest route, so an older socket
  opened with a stolen password is closed too.

## Credential lookup and the Redis cache

The monolith reads credentials directly from PostgreSQL through `DatabaseChargerCredentialSource`.
The split gateway has no database; `RedisChargerCredentialSource` uses Redis as a cache and asks
Core on a miss:

```
gateway -> Redis cache -> hit:  compare the hash locally
                       -> miss: ask Core -> Core reads PostgreSQL, fills the cache, replies
```

### Cache format and invalidation

- Key: `medinilla.ocpp.credential.{chargerId}`; a Redis hash with fields `v` (version as an integer)
  and `r` (serialized `ChargerCredentialRecord` protobuf: version, revoked, salt, hash, iterations).
- Only the hash record is stored; plain passwords never travel through Redis.
- TTL: `RedisTransportOptions.CredentialTtl`, default 10 minutes. The core host reads
  `Redis:CredentialTtl` (`TimeSpan`, for example `00:10:00`).
- **Only Core writes the cache.** `RedisChargerCredentialNotifier` writes the new record after every
  commit (creation, password change, revoke); the gateway never writes or deletes entries.
- Writes use an atomic Redis script. It refuses to overwrite a stored version newer than the incoming
  one, otherwise writes `v` and `r` and refreshes the TTL. Equal versions refresh the TTL. A revoke
  writes a record with `Revoked = true` and a higher version instead of deleting the key, so a slow
  lookup cannot put an old password back.
- Unknown chargers are answered but not cached; rate limiting limits floods of invented identities.
- On a cached mismatch or revoked record, the gateway makes one refresh lookup. A charger whose
  password changed therefore is not refused because of a stale cache entry.

### Request/reply on the existing queues

A miss or refresh publishes a `QueuedMessageRequest` with `CredentialRequest { RequestId, Refresh }`
on the work queue (`medinilla.core.request`, configured by `Comms:RequestQueue` on the gateway). Core
handles credential requests before the protocol check and replies with a `QueuedMessageResponse`
carrying `CredentialReply { RequestId, Status, Record }` on the gateway's delivery channel
(`medinilla.ws.{instanceId}.response`). The delivery reader matches the reply by `RequestId`.
Waiters for the same charger share one request; the tracker holds at most 1,000 pending requests.
The timeout is `RedisTransportOptions.CredentialRequestTimeout`, default 3 seconds. Late or unknown
replies are ignored.

The disconnect broadcast uses the channel `medinilla.ocpp.credential.disconnect` with
`ChargerCredentialDisconnect { ClientIdentifier, Revoked }`; every gateway subscribes through
`RedisCredentialDisconnectSubscriber`.

## Failure modes

| Situation | Behaviour |
| --- | --- |
| Core is down, gateway has a cached matching record | The charger connects; the cached hash is compared locally. |
| Core is down, gateway misses the cache or refreshes | The request waits up to the 3-second timeout, then returns `Unavailable` and the gateway answers `503`. |
| Core is down during a periodic recheck | The recheck gets `Unavailable`, logs a warning and keeps the connection. |
| Redis is down on the split gateway | The cache read fails, the lookup returns `Unavailable` and the gateway answers `503`, even if Core is running. |
| Core commits but Redis/the notifier is down | `propagated = false`; the commit stays. A stale cached password can keep working until its TTL expires, and no disconnect is broadcast. |
| PostgreSQL is down in the monolith | `DatabaseChargerCredentialSource` catches the error and returns `Unavailable`; the gateway answers `503`. |

## Trusted proxies and TLS

A production gateway expects HTTPS at the socket. When a reverse proxy terminates TLS, configure
the proxy addresses in `Gateway:TrustedProxies`:

```json
{
  "Gateway": {
    "TrustedProxies": [ "10.0.0.0/8", "192.0.2.10" ]
  }
}
```

Each entry is an IP address or CIDR network. `UseOcppGatewayForwardedHeaders` accepts only
`X-Forwarded-For` and `X-Forwarded-Proto` from those proxies and clears the framework's default
loopback trust. With an empty list (the default) forwarded headers are ignored. Without the proxy
configured, the gateway sees plain HTTP and every charger receives `403 Forbidden`. Forwarded headers
from an untrusted address are ignored. An invalid entry throws `InvalidOperationException` when the
middleware is configured. Both `Medinilla.Core.WebApi` and `Medinilla.Monolith` call the middleware
before WebSockets.

## Development settings and auto-registration

Base `appsettings.json` files keep the strict defaults: anonymous access, insecure transport and
auto-registration are all off. The hosts load `appsettings.Development.json` when the environment is
`Development` (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT`):

| Host | Development settings |
| --- | --- |
| `Medinilla.Core.WebApi` | `Gateway:AllowAnonymous = true`, `Gateway:AllowInsecureTransport = true` |
| `Medinilla.Core.Service` | `Provisioning:AutoRegisterAccountName = "MedinillaTest-Core"` |
| `Medinilla.Monolith` | `Gateway:AllowAnonymous = true`, `Gateway:AllowInsecureTransport = true`, `Provisioning:AutoRegisterAccountName = "MedinillaTest-Core"` |

`Gateway:AllowAnonymous`, `Gateway:AllowInsecureTransport` and
`Provisioning:AutoRegisterAccountName` are rejected at startup outside `Development`.

Auto-registration applies only after a charger has passed the gateway. An unknown charger has no
credential, so `BasicChargerAuthenticator` answers `404` before `BootNotification`; to let it reach
Core and create the station under the configured account, `Gateway:AllowAnonymous` must also be on.
The two settings work together: `Gateway:AllowAnonymous` lets the unknown socket in, and
`Provisioning:AutoRegisterAccountName` decides whether `BootNotification` creates it. The named
account must already exist. `src/dev/seed.sql` creates `MedinillaTest-Core` only for this development
path; in a split development setup Core needs the auto-registration setting and the gateway needs
anonymous access. Production chargers are created through the gRPC provisioning calls instead.
