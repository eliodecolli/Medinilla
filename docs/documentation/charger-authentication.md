---
title: Charger Authentication
description: Charger provisioning, HTTP Basic authentication, credential cache and failure modes.
sidebar_position: 9
---

# Charger Authentication

With Basic authentication, only known chargers can connect. A charger authenticates with its current
password or with a pending rotation key (see [Key rotation (OCPP 1.6)](#key-rotation-ocpp-16)). The
check runs at the gateway before the WebSocket upgrade. It applies to OCPP 2.0.1 and OCPP 1.6 alike.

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
The monolith and the core container image listen on every network interface on port 5005, so block it
with a firewall where the host is reachable from outside.

### Password input

A request supplies either `password_hex` or `password_text`, never both:

- `password_hex` is hexadecimal bytes. The password is handled as bytes end to end, because OCPP 1.6
  keys are not necessarily UTF-8 text.
- `password_text` is encoded as UTF-8.
- With neither, the server generates one. `format = TEXT_40` generates 40 typeable characters
  (`PasswordFormat`); `format = HEX_KEY_BYTES` (the default) generates 20 random bytes.

Accepted length is 16 to 40 bytes; anything else is `INVALID_ARGUMENT`. The response always contains
lower-case `password_hex` and contains a non-empty `password_text` only when the password was supplied or
generated as text. The plain password is returned once and is never stored or logged; only a salted
PBKDF2-SHA256 hash (16-byte salt, 32-byte output, 100,000 iterations) is stored. Comparison uses
`CryptographicOperations.FixedTimeEquals`. The hasher also accepts a password of exactly 40 hexadecimal
characters when the 20 bytes it represents match the stored hash, for the current and the pending key.

`client_identifier` and account names are 1 to 48 characters without `:`, `|` or control characters.
`SetChargerPassword` clears a revoked flag and any pending rotation. `RevokeChargerCredential` keeps
the row, empties the hash, sets the revoked flag and clears any pending rotation. `Version` starts at
1 and rises by one on every change, including starting, replacing and completing a key rotation; it is
the concurrency token. A conflict is attempted up to 5 times in total and then returns `ABORTED` from
`ProvisioningService`. `KeyVersion` is the current key version and `PendingKeyVersion` the pending
rotation key version, so `Version` can be higher than `KeyVersion`. No credential row is deleted, so
the version keeps rising. On a station without a credential row, `SetChargerPassword` creates one at
version 1 and `RevokeChargerCredential` creates a revoked row at version 1.

`CreateCharger` applies the same defaults as a first boot (account settings, tariff, authorization
details, default user) and leaves `ModifiedAt` null, so the first `BootNotification` still produces
`BootupResult.FirstBoot`. A boot updates the station's vendor and model.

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
failure is logged as an error. In the split deployment the old password can keep working until the
cache entry expires (see [Failure modes](#failure-modes)). The database change is never rolled back.
The OCPP 1.6 rotation call returns no `propagated` field.

## Key rotation (OCPP 1.6)

`Ocpp16Service.RotateAuthorizationKey` on the core and monolith gRPC hosts rotates the OCPP 1.6
`AuthorizationKey`. The request has `client_identifier` and `replace_pending` (default `false`); the
response has `error` and `correlation_id` only. The server generates a 20-byte key and sends it as 40
lower-case hex characters; the key is never returned. There is no equivalent rotation call for OCPP
2.0.1.

`ChangeConfiguration` refuses the OCPP 1.6 `AuthorizationKey` key in any casing and points to
`RotateAuthorizationKey`. `AuthorizationKey` values reported by a charger in `GetConfiguration` are
ignored: they are not stored, logged or returned by `ListStoredConfiguration`.

### Rotation flow

1. The server checks that the charger is connected with OCPP 1.6. A disconnected or wrong-protocol
   charger returns an error and leaves any pending rotation unchanged.
2. It stores the new key as the pending key: the current key stays current, the pending key gets its
   own version and PBKDF2-SHA256 hash, and `Version` rises by one. A revoked credential or an existing
   pending rotation with `replace_pending = false` returns an error. If the station has no credential
   row, this creates one with an empty current hash and the pending key at version 2.
3. It sends `ChangeConfiguration` with `AuthorizationKey` set to the hex key. If submission fails
   because the charger is not connected or the protocol is not supported, the pending key is cleared.
   Other send failures leave it in place because the charger may have received the message.

Both keys work until the charger accepts the new one or logs in with it. In the split deployment the
old key keeps working until Core processes the `Accepted` reply or login report. The current key is the
charger's existing password; the pending key is the new one. Only hashes of both keys are stored. In
the split deployment the OCPP message carrying the hex key passes through Redis once inside the
outgoing `QueuedMessageResponse`; in the monolith it goes directly to the socket. The key is not
logged or stored in the database as text.

### Replies and login

| Event | Result |
| --- | --- |
| `ChangeConfiguration` reply `Accepted` | The pending key becomes current (`KeyVersion`), the pending key is cleared, `Version` rises by one, and sockets using an older key version close with `Credential changed`. The old key stops working. |
| Reply `Rejected` or `NotSupported` | The pending key is cleared, `Version` rises by one, and the current key stays in use. The new key stops working. No socket closes. |
| Reply `RebootRequired`, unknown or unreadable status, OCPP CALLERROR, or no reply | The pending key is kept, so both keys keep working. |
| Charger logs in with the pending key | The pending key becomes current and is cleared, `Version` rises by one, the old key stops working, and sockets using an older key version close with `Credential changed`. The connection that logged in with the new key stays open. In the split deployment the gateway queues the login report; until Core processes it, the old key still works. |

In the split deployment a reply takes effect when Core processes it, so the old key keeps working
after `Accepted` and the pending key keeps working after `Rejected` or `NotSupported` until then.

Replies and login reports for an older message or key version change nothing. For an OCPP CALLERROR on
`ChangeConfiguration`, the router logs and stores only the error code, not the description or details,
and the pending key is kept.

Setting a password or revoking the credential clears any pending rotation. `replace_pending = true`
replaces the pending hash immediately. If the charger already took the replaced key and no longer has
the old current key, replacing it removes the only key the charger has, so the charger can be locked
out until a new key is installed or the password is changed. Use it only when the charger lost the
replaced key.

Login reporting uses `IChargerCredentialLoginReporter.ReportPendingKeyLoginAsync(chargerId, keyVersion)`.
The monolith promotes the pending key directly. The split gateway publishes a `QueuedMessageRequest`
with `KeyLoginReport { KeyVersion }` on the work queue, and Core's `KeyLoginReportHandler` (selected by
`CoreMessageDispatcher`) calls `PromotePendingKeyAsync`. The split gateway allows the login as soon as the report is queued, so the
old key still works until Core processes that report. If reporting fails, the authenticator logs a
warning and still allows the login.

The gRPC response reports failures in `error` and returns the OCPP message id in `correlation_id`. It
does not include the key or a propagation flag.

## Gateway authentication flow

`BasicChargerAuthenticator` is the default `IChargerAuthenticator`. `Gateway:AllowAnonymous = true`
replaces it with `AllowAllChargerAuthenticator`, which allows every WebSocket request without checking
TLS, credentials or rate limits and stores no key version; the configuration overload rejects this
outside `Development`.

1. **TLS check.** The request must be HTTPS (`Request.IsHttps`, which includes a trusted
   `X-Forwarded-Proto`), unless `Gateway:AllowInsecureTransport` is on (Development only). Plain HTTP
   is refused before the password is read.
2. **Basic header.** The header must be `Authorization: Basic ...`. The decoded bytes must start
   with `clientIdentifier + ":"` in UTF-8. The username must equal the identity in the URL; the rest
   is the password as bytes, never converted to text. For a 20-byte key, a charger may send either the
   raw 20 bytes or its 40 hexadecimal characters.
3. **Rate limit.** An attempt is counted before the password is checked.
4. **Lookup.** `IChargerCredentialSource` returns the record (`Found`), `Unknown` or `Unavailable`.
5. **Verify.** A matching, non-revoked current or pending key is allowed. The connection stores the
   key version that matched (`EffectiveKeyVersion` for the current key or `PendingKeyVersion` for a
   pending key). A password of exactly 40 hexadecimal characters also matches when the 20 bytes it
   represents match the current or pending key hash. A pending-key login is reported to
   `IChargerCredentialLoginReporter` for promotion. In the split deployment the report is queued, so the
   old key still works until Core processes it. On a mismatch or a revoked record the authenticator asks
   the source once more with `refresh: true` (rate limited per charger) before refusing.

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

The limiter is in memory, each of its three tables is bounded to 10,000 entries, and it uses
`TimeProvider`:

- 5 attempts per pair of identity and remote address per minute.
- 50 failed attempts per remote address per minute.
- 5 refresh lookups per charger per minute.

An unavailable source cancels its attempt and is not counted as a failure. A successful login clears
the pair limit for that charger and address. IPv4-mapped IPv6 addresses are normalized to IPv4, and
IPv6 addresses are grouped by `/64`.

### Live connections

- **A newer connection on the same gateway replaces the old one.** `ConnectionRegistry.Register` closes
  the previous socket of the same charger with `Superseded by a new connection`, not
  `Credential changed`.
- **Recheck.** Each authenticated socket checks the credential source right after connecting and
  registering its route, and every 5 minutes. An unavailable source keeps the connection and logs a
  warning. An unknown record closes it with `Credential no longer exists`, a revoked record with
  `Credential revoked`, and a record whose current (`EffectiveKeyVersion`) and pending key versions
  both differ from the stored key version with `Credential changed`. A non-revoked record whose
  `Version` is lower than the connection's key version is ignored. A connection that used the pending
  key stays open when that key becomes current; a connection that used the old key closes when the
  pending key is promoted. Connections accepted through `AllowAnonymous` have no credential version
  and are not rechecked.
- **Password change, revoke and key promotion close live sockets.** After the cache update, Core
  broadcasts a disconnect on Redis (or the monolith notifier closes local sockets directly), and every
  gateway calls `IChargerConnections.CloseAsync`. A revoke closes every socket of the charger with
  `Credential revoked`. Any other change sends the new key version and closes sockets whose stored key
  version is lower, and sockets without a stored key version (such as anonymous connections), with
  `Credential changed`; sockets at the same or a higher version stay open. A create, rotation start,
  rotation reject and rotation cancel do not close sockets. The broadcast reaches all gateways, not
  only the one holding the newest route, so an older socket opened with a stolen password is closed
  too.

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
  and `r` (serialized `ChargerCredentialRecord` protobuf: `Version`, `Revoked`, `Salt`, `Hash`,
  `Iterations`, `KeyVersion`, `PendingKeyVersion`, `PendingSalt`, `PendingHash`, `PendingIterations`).
- Only the hash record is stored in the cache; passwords are never stored there. The OCPP 1.6
  rotation command does carry the new key hex through Redis once in the split deployment (see
  [Key rotation](#key-rotation-ocpp-16)).
- TTL: `RedisTransportOptions.CredentialTtl`, default 10 minutes. The core host reads
  `Redis:CredentialTtl` (`TimeSpan`, for example `00:10:00`).
- **Only Core writes the cache.** `RedisChargerCredentialNotifier` writes the new record after every
  commit (creation, password change, revoke, rotation start, accept, reject, cancel and promote).
  `RedisCredentialRequestHandler` also writes the record when it answers a gateway lookup with
  `Found`. The gateway never writes or deletes entries.
- Writes use an atomic Redis script. It refuses to overwrite a stored version newer than the incoming
  one, otherwise writes `v` and `r` and refreshes the TTL. Equal versions also overwrite the record and
  refresh the TTL. A revoke writes a record with `Revoked = true` and a higher version instead of
  deleting the key, so a slow lookup cannot put an old password back.
- Unknown chargers are answered but not cached; rate limiting limits floods of invented identities.
- On a cached mismatch or revoked record, the gateway makes one refresh lookup while the per-charger
  refresh limit allows. A charger whose password changed therefore is not refused because of a stale
  cache entry.

### Request/reply on the existing queues

A miss or refresh publishes a `QueuedMessageRequest` with `CredentialRequest { RequestId, Refresh }`
on the work queue (`medinilla.core.request`; the gateway binds `Comms:RequestQueue` and Core binds
`RequestQueue`, see [Configuration](./configuration.md)). Core handles credential requests before the
protocol check and replies with a `QueuedMessageResponse` carrying
`CredentialReply { RequestId, Status, Record }` on the gateway's delivery channel
(`medinilla.ws.{instanceId}.response`). A pending-key login in the split deployment publishes the same
envelope with `KeyLoginReport { KeyVersion }` instead; Core selects `KeyLoginReportHandler` before the
payload and promotes the pending key without a reply, and a missing rotation service is logged as an
error by `CoreMessageDispatcher`. Until Core handles it, the old key still works. The delivery reader
matches the reply by `RequestId`.

Waiters for the same charger share one request; the tracker holds at most 1,000 pending requests,
and requests for another charger return `Unavailable` when it is full. The timeout is
`RedisTransportOptions.CredentialRequestTimeout`, default 3 seconds. Late or unknown replies are
ignored.

The disconnect broadcast uses the channel `medinilla.ocpp.credential.disconnect` with
`ChargerCredentialDisconnect { ClientIdentifier, Revoked, KeyVersion }`; every gateway subscribes
through `RedisCredentialDisconnectSubscriber`.

## Failure modes

| Situation | Behaviour |
| --- | --- |
| Core is down, gateway has a cached matching record | The charger connects; the cached hash is compared locally. |
| Core is down, gateway misses the cache or refreshes | The request waits up to the 3-second timeout, then returns `Unavailable` and the gateway answers `503`. |
| Core is down during a periodic recheck | A cache hit still succeeds; a cache miss waits for the 3-second timeout, gets `Unavailable`, logs a warning and keeps the connection. |
| Redis is down on the split gateway | The cache read fails, the lookup returns `Unavailable` and the gateway answers `503`, even if Core is running. |
| Core commits but Redis/the notifier is down | `propagated = false`; the commit stays. If the cache was not updated, a stale cached password can keep working until its TTL expires, and no disconnect is broadcast. |
| PostgreSQL is down in the monolith | `DatabaseChargerCredentialSource` catches the error and returns `Unavailable`; the gateway answers `503`. |
| PostgreSQL is down on Core in the split deployment | `DatabaseChargerCredentialSource` returns `Unavailable`, Core replies `Unavailable`, and the gateway answers `503`. |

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
configured, the gateway sees plain HTTP and, with Basic authentication, every charger receives
`403 Forbidden`. Forwarded headers from an untrusted address are ignored. An invalid entry throws
`InvalidOperationException` when the middleware is configured. Both `Medinilla.Core.WebApi` and
`Medinilla.Monolith` call the middleware before WebSockets.

## Development settings and auto-registration

Base `appsettings.json` files keep the strict defaults: anonymous access, insecure transport and
auto-registration are all off. The hosts load `appsettings.Development.json` when the environment is
`Development` (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT`):

| Host | Development settings |
| --- | --- |
| `Medinilla.Core.WebApi` | `Gateway:AllowAnonymous = true`, `Gateway:AllowInsecureTransport = true` |
| `Medinilla.Core.Service` | `Provisioning:AutoRegisterAccountName = "MedinillaTest-Core"` |
| `Medinilla.Monolith` | `Gateway:AllowAnonymous = true`, `Gateway:AllowInsecureTransport = true`, `Provisioning:AutoRegisterAccountName = "MedinillaTest-Core"` |

The hosts that read `Gateway:AllowAnonymous`, `Gateway:AllowInsecureTransport` and
`Provisioning:AutoRegisterAccountName` reject them at startup outside `Development`.

Auto-registration applies only after a charger has passed the gateway. An unknown charger has no
credential, so `BasicChargerAuthenticator` answers `404` before `BootNotification`; to let it reach
Core and create the station under the configured account, `Gateway:AllowAnonymous` must also be on.
The two settings work together: `Gateway:AllowAnonymous` lets the unknown socket in, and
`Provisioning:AutoRegisterAccountName` decides whether `BootNotification` creates it. The named
account must already exist. Auto-registration creates only the station, with no credential row, so set
a password through `SetChargerPassword` before turning anonymous access off. `src/dev/seed.sql`
creates `MedinillaTest-Core` only for this development path; in a split development setup Core needs
the auto-registration setting and the gateway needs anonymous access. Production chargers are created
through the gRPC provisioning calls instead.
