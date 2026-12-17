---
title: Gateway
description: WebSocket endpoint, per-connection socket and connection registry.
sidebar_position: 8
---

# Gateway

Project: `Medinilla.Gateway` (`src/Core/Medinilla.Gateway`)

Accepts charger WebSockets and hands frames to `IChargerIngress`. The component references only `Medinilla.Core.Abstractions`; it does not know which transport or core version is on the other side. Hosts wrap `IChargerIngress` and `IChargerConnections` with `Medinilla.Sequencing` so calls are sequenced per connection at the gateway.

## Entry points

`GatewayServiceCollectionExtensions.cs`

```csharp
public static IServiceCollection AddOcppWebSocketGateway(
    this IServiceCollection services,
    Action<GatewayOptions>? configure = null)
```

Registers `GatewayOptions`, `ConnectionRegistry` (also exposed as `IChargerConnections`), the `IChargerAuthenticator` (allow-all default when none is registered), `TimeProvider`, and a transient `ChargerSocket`.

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
| Accepted | WebSocket upgrade; `ChargerSocket.Consume` runs until the socket closes |

`IChargerAuthenticator` runs before the upgrade, so a rejection never accepts the socket. The default `AllowAllChargerAuthenticator` accepts every charger; register another implementation to replace it.

## Subprotocol choice

`GatewayOptions.Protocols` holds the accepted subprotocols in preference order and defaults to `["ocpp2.0.1"]`. The endpoint inspects `WebSocketRequestedProtocols` and picks the first configured protocol the client requested; if none match, it falls back to `Protocols[0]`. The chosen value is passed to `AcceptWebSocketAsync` and stored on `ChargerSession.Protocol`. The socket is accepted with compression enabled.

## `ChargerSocket`

`ChargerSocket.cs` — one instance per accepted connection, created as transient and disposed in the endpoint's `finally`.

```csharp
ChargerSocket(
    ILogger<ChargerSocket> logger,
    IChargerIngress ingress,
    ConnectionRegistry registry,
    TimeProvider timeProvider)
```

Each socket gets a new connection id (a `Guid`). `Consume(WebSocket webSocket, string clientIdentifier, string protocol)`:

1. Builds `ChargerSession(clientIdentifier, connectionId, protocol, connectedAtUnixMs)`.
2. Calls `registry.Register(chargerId, connectionId, this)`.
3. Calls `ingress.ConnectAsync(session)`.
4. Enters the receive loop until the socket closes or the token cancels.
5. Cancels its token and calls `EndAsync`.

**Register before connect:** the socket is registered in `ConnectionRegistry` before `ConnectAsync` tells Core about the connection. A queued outbound CALL sent after the connect is processed can therefore be delivered to this socket immediately.

Received messages are forwarded with `await ingress.FrameAsync(session, frame)`. In hosts this is `SequencingChargerIngress`, which applies the per-connection inbound lane rules before forwarding to the inner ingress. A forwarding error is logged and that frame is dropped; the loop continues. Outbound writes go through `WriteAsync`, which returns `false` when the socket is not open and otherwise serialises text-frame writes under `_sendLock`.

`EndAsync` is idempotent: it removes this connection from the registry and publishes `DisconnectAsync(session)` through the ingress. `DisposeAsync` cancels the token, awaits `EndAsync`, closes an open socket with `NormalClosure` (`Service disposing`), and disposes the socket, send lock and token source.

## `ConnectionRegistry`

`ConnectionRegistry.cs` — `internal sealed class ConnectionRegistry : IChargerConnections`, registered as a singleton. Entries are keyed by charger id and store `(ConnectionId, ChargerSocket)`.

| Method | Behaviour |
| --- | --- |
| `Register(chargerId, connectionId, socket)` | Last registration wins: a reconnecting charger replaces its stale socket. |
| `Remove(chargerId, connectionId)` | Removes the entry only when its stored connection id matches; a stale connection's teardown cannot remove its successor. |
| `SendAsync(chargerId, connectionId, frame, ct)` | Drops and returns `false` when there is no entry or the stored connection id differs. Otherwise writes to the owning socket and returns its result. Deliveries for another connection id are dropped. In hosts, `SequencingChargerConnections` wraps this seam and applies the outbound lane rules before calling it. |

## Registration

```csharp
services.AddOcppWebSocketGateway();
// ... transport registration ...
services.AddOcppJSequencing();
// ...
app.UseWebSockets();
app.MapOcppWebSocketGateway();
```

Register an `IChargerAuthenticator` to replace the allow-all default. The gateway host (`Medinilla.Core.WebApi`) and `Medinilla.Monolith` compose it this way. `AddOcppJSequencing()` must run after both `IChargerIngress` and `IChargerConnections` are registered; it decorates both seams and registers the timeout sweeper. See [Sequencing](./sequencing.md).
