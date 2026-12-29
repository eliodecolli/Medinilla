---
title: Gateway
description: WebSocket endpoint, charger sockets and connection registry.
sidebar_position: 8
---

# Gateway

Project: `Medinilla.Gateway` (`src/Core/Medinilla.Gateway`)

Accepts charger WebSockets for OCPP 2.0.1 and OCPP 1.6J and hands frames to `IChargerIngress`. The component references only `Medinilla.Core.Abstractions`; it does not know which transport is on the other side. Each `ChargerSocket` is constructed with one `IOcppMessageQueue` (with `AddOcppJSequencing()`, a transient `OcppJMessageQueue` from `Medinilla.Sequencing`), drives its per-socket call sequencing and performs all socket I/O. See [Sequencing](./sequencing.md). Authentication and credential management are described in [Charger Authentication](./charger-authentication.md).

## Entry points

`GatewayServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddOcppWebSocketGateway(
    this IServiceCollection services,
    IConfiguration configuration,
    IHostEnvironment? environment = null)

public static IServiceCollection AddOcppWebSocketGateway(
    this IServiceCollection services,
    Action<GatewayOptions>? configure = null)
```

The configuration overload binds `GatewayOptions` from the `Gateway` section and rejects
`Gateway:AllowAnonymous` and `Gateway:AllowInsecureTransport` outside Development.
`AddOcppWebSocketGateway` registers `GatewayOptions`, `ConnectionRegistry` (also exposed as
`IChargerConnections`), `BasicChargerAuthenticator` by default (`AllowAllChargerAuthenticator` when
`Gateway:AllowAnonymous` is set), `TimeProvider`, a scoped `IChargerCredentialSource` that answers
unavailable unless the host registers a real one, a scoped `IChargerCredentialLoginReporter` that
does nothing unless the host or transport replaces it, and a transient `ChargerSocket`.
`ChargerSocket` depends on `IOcppMessageQueue`, so the host must also call `AddOcppJSequencing()`.
Without it the socket cannot be resolved: a host that validates the container on build fails at
startup; otherwise the first connection with a negotiated subprotocol that resolves the socket fails.

`UseOcppGatewayForwardedHeaders()` applies `X-Forwarded-For` and `X-Forwarded-Proto` only when
`Gateway:TrustedProxies` is non-empty and only from those addresses or networks. See
[Trusted proxies and TLS](./charger-authentication.md#trusted-proxies-and-tls).

`GatewayEndpointExtensions.cs`

```csharp
public static IEndpointConventionBuilder MapOcppWebSocketGateway(
    this IEndpointRouteBuilder endpoints,
    string pattern = "/ws/{clientIdentifier}")
```

The host keeps `app.UseWebSockets()`, then calls `app.MapOcppWebSocketGateway()`.

## Endpoint

Route: `GET /ws/{clientIdentifier}`

| Condition | HTTP response |
| --- | --- |
| Request is not a WebSocket request | `400 Bad Request` — `Only websocket connections are allowed.` |
| `clientIdentifier` is missing or empty | `400 Bad Request` — `Client Identifier must be provided.` |
| Unknown charger (after a well-formed Basic header) | `404 Not Found` — `Unknown charger.` |
| Missing/malformed credentials, wrong identity or password, revoked credential | `401 Unauthorized` — `Unauthorized.` with `WWW-Authenticate: Basic realm="ocpp"` |
| Plain HTTP without `Gateway:AllowInsecureTransport` (with `BasicChargerAuthenticator`) | `403 Forbidden` — `HTTPS is required.` |
| Rate limit exceeded | `429 Too Many Requests` — `Too many authentication attempts.` |
| Credential source unavailable | `503 Service Unavailable` — `Authentication is unavailable.` |
| No offered subprotocol matches `GatewayOptions.Protocols` (or the client offers none) | WebSocket upgrade without a `Sec-WebSocket-Protocol` header, then closed at once with `ProtocolError` (1002) and `No common subprotocol.`; no session is created |
| Accepted with a negotiated subprotocol | WebSocket upgrade; `ChargerSocket.Consume` runs until the socket closes, a close is requested or its token cancels |

`IChargerAuthenticator` runs before the upgrade, so a rejection never accepts the socket. The default
`BasicChargerAuthenticator` requires HTTP Basic credentials for the URL identity;
`Gateway:AllowAnonymous` (allowed only in Development by the configuration overload) switches to
`AllowAllChargerAuthenticator`, which allows every request without a TLS, credential or rate-limit
check and returns no credential version. See
[Charger Authentication](./charger-authentication.md) for the full flow, rate limits and status
codes.

A successful login records on the connection the key version it used: the record's effective key
version for the current password, or its pending key version for a pending key. A login with the
pending key also calls
`IChargerCredentialLoginReporter.ReportPendingKeyLoginAsync(chargerId, keyVersion)`. A reporting
failure is logged as a warning and does not reject the login. `AddOcppWebSocketGateway` registers a
no-op reporter unless the host replaces or pre-registers one: `AddMedinillaCore` registers
`DatabaseChargerCredentialLoginReporter`, and `AddRedisTransport(...).ForGateway()` registers
`RedisChargerCredentialLoginReporter`, which sends the key version on the work queue to Core.

## Subprotocol choice

`GatewayOptions.Protocols` holds the accepted subprotocols in preference order and defaults to `["ocpp2.0.1", "ocpp1.6"]`. OCPP 2.0.1 and OCPP 1.6J chargers use the same endpoint, `ChargerSocket` and queue. The endpoint inspects `WebSocketRequestedProtocols` and picks the first configured protocol the client requested, so the gateway order wins over the order the charger offered. There is no fallback: if no configured protocol matches or the client offered none, the handshake completes without a `Sec-WebSocket-Protocol` header and the endpoint closes the socket with `ProtocolError` (1002) and reason `No common subprotocol.` before creating a session or route. The chosen value is passed to `AcceptWebSocketAsync`, stored on `ChargerSession.Protocol`, and passed to Core with the connection route and frames; Core selects its protocol handler from it. The socket is accepted with compression enabled.

## `ChargerSocket`

`ChargerSocket.cs` — one instance per accepted connection, created as transient and disposed in the endpoint's `finally`.

```csharp
ChargerSocket(
    ILogger<ChargerSocket> logger,
    IChargerIngress ingress,
    ConnectionRegistry registry,
    IOcppMessageQueue queue,
    IServiceScopeFactory? scopeFactory = null)
```

Each socket gets a new connection id (a `Guid`) and one `IOcppMessageQueue` instance. `Consume(WebSocket webSocket, string clientIdentifier, string protocol, int? credentialVersion = null)`:

1. Builds `ChargerSession(clientIdentifier, connectionId, protocol)` and stores the authenticated credential key version (if any). Anonymous connections store none.
2. Calls `registry.Register(chargerId, connectionId, this)`; this closes a previous socket of the same charger.
3. Calls `ingress.ConnectAsync(session)` (in Redis this registers the charger route).
4. When a credential key version is stored and a scope factory is available, rechecks the credential source immediately and then starts a 5-minute recheck loop unless a close was requested. An unavailable source logs a warning and keeps the connection. A revoked record closes the socket with `Credential revoked`, an unknown charger with `Credential no longer exists`, and a record whose effective and pending key versions both differ from the connection's key version with `Credential changed`. A non-revoked record whose `Version` is lower than the connection's key version is ignored.
5. Starts the sweep loop: when `queue.SweepInterval` is positive, a `PeriodicTimer` calls `Apply(session, queue.Sweep())` on each tick and logs errors without stopping.
6. Enters the receive loop until the socket closes, a close is requested or the token cancels.
7. Cancels its token, awaits the sweep and recheck loops, and calls `EndAsync`.

**Register before connect:** the socket is registered in `ConnectionRegistry` before `ConnectAsync` registers its route. A queued outbound CALL sent once the route exists can therefore be delivered to this socket immediately.

Received messages are passed through `queue.FromCharger(frame)` and the returned actions are applied: `ToCore` frames go through `await ingress.FrameAsync(session, frame)`, and `ToCharger` frames are written to the socket. A failure while applying the actions is logged and the remaining actions are dropped; the loop continues. Outbound deliveries from Core come through `ConnectionRegistry.SendAsync` into `WriteAsync(frame)`, which returns `false` when there is no session or the socket is not open; otherwise it applies `queue.FromCore(frame)`, forwards any `ToCore` frames through `ingress.FrameAsync`, and returns whether every write succeeded. Raw writes are serialised under `_sendLock`, re-checking that the socket is open inside the lock.

`EndAsync` is idempotent: it removes this connection from the registry, applies `queue.Close()` (logging failures as a warning), and calls `ingress.DisconnectAsync(session)` afterwards. `DisposeAsync` cancels the token, stops the sweep and recheck loops, awaits `EndAsync`, closes an open socket with `NormalClosure` (`Service disposing`), and disposes the socket, send lock and token source. A WebSocket close waits up to 5 seconds before the socket is aborted.

## `ConnectionRegistry`

`ConnectionRegistry.cs` — `internal sealed class ConnectionRegistry : IChargerConnections`, registered as a singleton. Each charger entry maps every registered connection id to its `ChargerSocket` and records the latest `(ConnectionId, ChargerSocket)`.

| Method | Behaviour |
| --- | --- |
| `Register(chargerId, connectionId, socket)` | Last registration wins: adds the connection as the latest and closes the previous latest socket, if any, with `Superseded by a new connection`. |
| `Remove(chargerId, connectionId)` | Removes the connection id from the charger entry and clears the latest when it is that connection; another connection is untouched, so a stale teardown cannot remove its successor. Removes the charger entry when it has no sockets left. |
| `SendAsync(chargerId, connectionId, frame, ct)` | Drops and returns `false` when there is no entry or the latest connection id differs. Otherwise writes to the latest socket via `ChargerSocket.WriteAsync` (which runs the socket's `FromCore` queue) and returns its result. Deliveries for another connection id are dropped. |
| `CloseAsync(chargerId, reason, ct)` | Closes every socket of the charger on this gateway with the given reason. |
| `CloseAsync(chargerId, reason, keepCredentialKeyVersion, ct)` | Closes every socket of the charger except those whose stored connection key version is at or above `keepCredentialKeyVersion`; anonymous connections with no key version are also closed. A `null` threshold closes all sockets. |

`IChargerConnections` declares the four-argument `CloseAsync` overload with a default implementation
that calls the three-argument form; `ConnectionRegistry` overrides it to filter by key version.

## Registration

```csharp
services.AddOcppWebSocketGateway(configuration, environment);
// ... transport registration ...
services.AddOcppJSequencing();
// ...
app.UseOcppGatewayForwardedHeaders();
app.UseWebSockets();
app.MapOcppWebSocketGateway();
```

`Medinilla.Core.WebApi` and `Medinilla.Monolith` compose it this way. The default is
`BasicChargerAuthenticator`; the configuration overload rejects `Gateway:AllowAnonymous` and
`Gateway:AllowInsecureTransport` outside Development, while the `Action<GatewayOptions>` overload has
no environment check. `AddOcppJSequencing()` registers the transient `IOcppMessageQueue` that each
`ChargerSocket` resolves. Without it the socket cannot be resolved: a container validated on build
fails at startup, otherwise the first connection with a negotiated subprotocol fails when it resolves
the socket. See [Sequencing](./sequencing.md) and
[Charger Authentication](./charger-authentication.md).
