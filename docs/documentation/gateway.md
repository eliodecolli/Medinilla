---
title: Gateway
description: WebSocket endpoint, charger sockets and connection registry.
sidebar_position: 8
---

# Gateway

Project: `Medinilla.Gateway` (`src/Core/Medinilla.Gateway`)

Accepts charger WebSockets and hands frames to `IChargerIngress`. The component references only `Medinilla.Core.Abstractions`; it does not know which transport or core version is on the other side. Each `ChargerSocket` owns one `IOcppMessageQueue` from `Medinilla.Sequencing` and runs per-socket call sequencing itself.

## Entry points

`GatewayServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddOcppWebSocketGateway(
    this IServiceCollection services,
    Action<GatewayOptions>? configure = null)
```

Registers `GatewayOptions`, `ConnectionRegistry` (also exposed as `IChargerConnections`), the `IChargerAuthenticator` (allow-all default when none is registered), `TimeProvider`, and a transient `ChargerSocket`. `ChargerSocket` depends on `IOcppMessageQueue`, so the host must also call `AddOcppJSequencing()`; without it the socket cannot be resolved and the host fails at startup.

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
| `IChargerAuthenticator.AuthenticateAsync` returns `false` | `401 Unauthorized` — `Unauthorized.` |
| No offered subprotocol matches `GatewayOptions.Protocols` (or the client offers none) | WebSocket upgrade without a `Sec-WebSocket-Protocol` header, then closed at once with `ProtocolError` (1002) and `No common subprotocol.`; no session is created |
| Accepted with a negotiated subprotocol | WebSocket upgrade; `ChargerSocket.Consume` runs until the socket closes |

`IChargerAuthenticator` runs before the upgrade, so a rejection never accepts the socket. The default `AllowAllChargerAuthenticator` accepts every charger; register another implementation to replace it.

## Subprotocol choice

`GatewayOptions.Protocols` holds the accepted subprotocols in preference order and defaults to `["ocpp2.0.1", "ocpp1.6"]`. The endpoint inspects `WebSocketRequestedProtocols` and picks the first configured protocol the client requested, so the gateway order wins over the order the charger offered. There is no fallback: if no configured protocol matches or the client offered none, the handshake completes without a `Sec-WebSocket-Protocol` header and the endpoint closes the socket with `ProtocolError` (1002) and reason `No common subprotocol.` before creating a session or route. The chosen value is passed to `AcceptWebSocketAsync` and stored on `ChargerSession.Protocol`. The socket is accepted with compression enabled.

## `ChargerSocket`

`ChargerSocket.cs` — one instance per accepted connection, created as transient and disposed in the endpoint's `finally`.

```csharp
ChargerSocket(
    ILogger<ChargerSocket> logger,
    IChargerIngress ingress,
    ConnectionRegistry registry,
    IOcppMessageQueue queue)
```

Each socket gets a new connection id (a `Guid`) and one `IOcppMessageQueue` instance. `Consume(WebSocket webSocket, string clientIdentifier, string protocol)`:

1. Builds `ChargerSession(clientIdentifier, connectionId, protocol)`.
2. Calls `registry.Register(chargerId, connectionId, this)`.
3. Calls `ingress.ConnectAsync(session)` (in Redis this registers the charger route).
4. Starts the sweep loop: when `queue.SweepInterval` is positive, a `PeriodicTimer` calls `Apply(session, queue.Sweep())` on each tick and logs errors without stopping.
5. Enters the receive loop until the socket closes or the token cancels.
6. Cancels its token, awaits the sweep loop, and calls `EndAsync`.

**Register before connect:** the socket is registered in `ConnectionRegistry` before `ConnectAsync` registers its route. A queued outbound CALL sent once the route exists can therefore be delivered to this socket immediately.

Received messages are passed through `queue.FromCharger(frame)` and the returned actions are applied: `ToCore` frames go through `await ingress.FrameAsync(session, frame)`, and `ToCharger` frames are written to the socket. A forwarding error is logged and the frame is dropped; the loop continues. Outbound deliveries from Core come through `ConnectionRegistry.SendAsync` into `WriteAsync(frame)`, which returns `false` when there is no session or the socket is not open and otherwise applies `queue.FromCore(frame)`. Raw writes are serialised under `_sendLock`, re-checking that the socket is open inside the lock.

`EndAsync` is idempotent: it removes this connection from the registry, applies `queue.Close()` (logging failures as a warning), and calls `ingress.DisconnectAsync(session)` afterwards. `DisposeAsync` cancels the token, stops the sweep loop, awaits `EndAsync`, closes an open socket with `NormalClosure` (`Service disposing`), and disposes the socket, send lock and token source.

## `ConnectionRegistry`

`ConnectionRegistry.cs` — `internal sealed class ConnectionRegistry : IChargerConnections`, registered as a singleton. Entries are keyed by charger id and store `(ConnectionId, ChargerSocket)`.

| Method | Behaviour |
| --- | --- |
| `Register(chargerId, connectionId, socket)` | Last registration wins: a reconnecting charger replaces its stale socket. |
| `Remove(chargerId, connectionId)` | Removes the entry only when its stored connection id matches; a stale connection's teardown cannot remove its successor. |
| `SendAsync(chargerId, connectionId, frame, ct)` | Drops and returns `false` when there is no entry or the stored connection id differs. Otherwise writes to the owning socket via `ChargerSocket.WriteAsync` (which runs the socket's `FromCore` queue) and returns its result. Deliveries for another connection id are dropped. |

## Registration

```csharp
services.AddOcppWebSocketGateway();
// ... transport registration ...
services.AddOcppJSequencing();
// ...
app.UseWebSockets();
app.MapOcppWebSocketGateway();
```

Register an `IChargerAuthenticator` to replace the allow-all default. The gateway host (`Medinilla.Core.WebApi`) and `Medinilla.Monolith` compose it this way. `AddOcppJSequencing()` registers the transient `IOcppMessageQueue` that each `ChargerSocket` resolves; a gateway host without it fails at startup because the socket cannot be resolved. See [Sequencing](./sequencing.md).
