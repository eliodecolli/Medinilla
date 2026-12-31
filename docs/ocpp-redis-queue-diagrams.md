# OCPP Redis queue diagrams

Diagrams for the split Redis deployment (`Medinilla.Core.WebApi` and `Medinilla.Core.Service`). The
single-process `Medinilla.Monolith` wires the same ports in memory through
`Medinilla.Transport.InProcess`. Envelope fields are in [Contracts](./documentation/contracts.md); details
are in [Message Queueing](./documentation/index.md), [Transport](./documentation/transport.md),
[Redis Delivery](./documentation/redis-delivery.md), [Sequencing](./documentation/sequencing.md),
[Routing Table](./documentation/routing-table.md), [Gateway](./documentation/gateway.md),
[Charger Authentication](./documentation/charger-authentication.md),
[CSMS Service](./documentation/csms-service.md) and [Message Flows](./documentation/message-flows.md).

## Components and Redis keys

```mermaid
flowchart LR
    CS["Charger"] <-->|"WebSocket<br/>ocpp2.0.1 or ocpp1.6"| WS["ChargerSocket<br/>OcppJMessageQueue"]

    subgraph Gateway["Gateway host: Medinilla.Core.WebApi (split Redis)"]
        AUTH["BasicChargerAuthenticator"]
        WS
        REG["ConnectionRegistry"]
        ING["RedisChargerIngress"]
        GK["GatewayRouteKeeper"]
        DR["RedisDeliveryWorker<br/>RedisDeliveryReader"]
        CREDSRC["RedisChargerCredentialSource"]
        CREP["RedisChargerCredentialLoginReporter"]
        SUB["RedisCredentialDisconnectSubscriber"]
    end

    subgraph Redis
        WORK[["work queue LIST<br/>medinilla.core.request"]]
        DEL[["delivery LIST per host<br/>medinilla.ws.{instanceId}.response"]]
        ROUTE[("medinilla.ocpp.route.{c}<br/>routingKey|connId|protocol<br/>TTL 90s")]
        OUT[("routing:out:{msgId}<br/>action<br/>TTL 1h")]
        CACHE[("medinilla.ocpp.credential.{c}<br/>hash v,r<br/>TTL 10m")]
        DISC[/"pub/sub<br/>medinilla.ocpp.credential.disconnect"/]
        EVENTS[["event stream<br/>medinilla:{webhooks}:events"]]
    end

    subgraph Core["Core.Service host (split Redis)"]
        LOOP["RedisWorkQueueWorker"]
        DISP["CoreMessageDispatcher"]
        CREDREQ["RedisCredentialRequestHandler"]
        KEYLOGIN["KeyLoginReportHandler"]
        COMMS["OcppCommsHandler"]
        ROT["ChargerProvisioningService<br/>IChargerCredentialRotationService"]
        O16["Ocpp16ConfigurationOperations"]
        ROUTER["OcppCallRouter<br/>keyed by protocol"]
        NOTIFY["RedisChargerCredentialNotifier"]
        EVTP["RedisChargerEventPublisher"]
        GRPC["MedinillaGrpc / Ocpp16Grpc"]
        PROVGRPC["ProvisioningGrpc"]
    end

    AUTH --> CREDSRC
    AUTH --> CREP
    WS --> REG
    WS -->|"ConnectAsync / FrameAsync / DisconnectAsync"| ING
    WS -->|"recheck"| CREDSRC
    DR -->|"SendAsync"| REG
    REG -->|"WriteAsync"| WS
    ING -->|"register / unregister"| ROUTE
    ING -->|"RPUSH OcppFrame / ClientDisconnect"| WORK
    GK -->|"refresh every 30s"| ROUTE
    CREDSRC -->|"read"| CACHE
    CREDSRC -->|"RPUSH CredentialRequest"| WORK
    CREP -->|"RPUSH KeyLoginReport"| WORK
    SUB -->|"CloseAsync"| REG
    DISC --> SUB

    LOOP -->|"BLPOP"| WORK
    LOOP -->|"Task.Run"| DISP
    DISP --> CREDREQ
    DISP --> KEYLOGIN
    DISP --> COMMS
    KEYLOGIN -->|"PromotePendingKeyAsync"| ROT
    COMMS --> ROUTER
    CREDREQ -->|"write cache if Found"| CACHE
    CREDREQ -->|"RPUSH CredentialReply"| DEL
    ROUTER -->|"GET"| ROUTE
    ROUTER <--> OUT
    ROUTER -->|"ChargerTransport / RedisSender"| DEL
    GRPC -->|"SubmitCallAsync (2.0.1)"| ROUTER
    GRPC --> O16
    O16 -->|"SubmitCallAsync (1.6)"| ROUTER
    O16 --> ROT
    PROVGRPC --> ROT
    ROT --> NOTIFY
    NOTIFY -->|"write cache"| CACHE
    NOTIFY -->|"publish broadcast"| DISC
    EVTP -->|"XADD"| EVENTS
    DEL -->|"BLPOP per host"| DR
```

The work queue defaults to `medinilla.core.request` (`RedisTransportOptions.WorkQueue`). Each gateway
host generates an instance id at startup and owns the delivery list `medinilla.ws.{instanceId}.response`
(see [Instance Identity](./documentation/instance-identity.md)). Routes store
`routingKey|connectionId|protocol`; the routing table stores `messageId` to action.

## Inbound CALL (charger to CSMS)

```mermaid
sequenceDiagram
    participant CS as Charger
    participant GW as Gateway host
    participant R as Redis
    participant C as Core

    CS->>GW: CALL
    GW->>GW: queue.FromCharger(frame)
    alt inbound lane free
        GW->>R: RPUSH work queue<br/>QueuedMessageRequest(OcppFrame, protocol, connId, routingKey)
        R-->>C: RedisWorkQueueWorker BLPOP
        C->>C: CoreMessageDispatcher -> OcppCommsHandler<br/>keyed OcppCallRouter.HandleFrameAsync
        C->>C: resolve action, validate boot state, execute
        C->>R: GET medinilla.ocpp.route.{c}
        Note over C: if no route, fall back to frame routingKey + connId
        C->>R: RPUSH delivery list<br/>QueuedMessageResponse(OcppFrame reply)
        R-->>GW: RedisDeliveryWorker BLPOP on this host's list
        GW->>GW: ConnectionRegistry matches latest connId<br/>socket.WriteAsync -> queue.FromCore(reply)
        GW->>CS: CALLRESULT or CALLERROR
    else lane busy, buffered (InboundQueueLimit 3)
        Note over GW: wait for the in-flight reply or timeout
    else buffer full
        GW->>CS: CALLERROR GenericError "Inbound queue full."
    end
```

A reply is sent directly through `IChargerTransport`, not back through the work queue. Invalid CALLs
with a readable id get the protocol format error (`FormatViolation` in 2.0.1, `FormationViolation` in
1.6). Unknown actions get `NotImplemented`; a station whose registration status is not `Accepted` gets
`SecurityError` (except `BootNotification`); invalid payloads get the format error; exceptions that
escape an action get `InternalError`. An unsupported message type gets `MessageTypeNotSupported` in
2.0.1 when its id is readable, and is ignored in 1.6.

## Outbound CALL (CSMS to charger)

```mermaid
sequenceDiagram
    participant G as gRPC caller
    participant C as Core router
    participant R as Redis
    participant GW as Gateway host
    participant CS as Charger

    G->>C: SubmitCallAsync(chargerId, request)
    C->>R: GET medinilla.ocpp.route.{c}
    alt no route
        C-->>G: ChargerNotConnected
    else route protocol differs from router
        C->>C: record failed audit row
        C-->>G: OcppProtocolNotSupported
    else route matches
        C->>C: RegisterExecution(msgId, action)
        C->>R: SET routing:out:{msgId} action TTL 1h
        C->>R: RPUSH delivery list<br/>QueuedMessageResponse(OcppFrame CALL, connId)
        C-->>G: accepted
    end
    Note over C,R: routing add or send failure records "Error contacting charging station",<br/>removes the routing entry and rethrows

    R-->>GW: RedisDeliveryReader BLPOP
    GW->>GW: ConnectionRegistry matches latest connId<br/>socket.WriteAsync -> queue.FromCore(CALL)
    alt outbound lane free
        GW->>CS: CALL
    else lane busy
        Note over GW: buffer in socket with no length limit
    end
    CS->>GW: CALLRESULT or CALLERROR
    GW->>GW: queue.FromCharger matches outbound id
    GW->>R: RPUSH work queue(OcppFrame reply)
    opt queued outbound CALL released
        GW->>CS: next CALL
    end
    R-->>C: RedisWorkQueueWorker BLPOP
    C->>C: OcppCallRouter -> HandleOutboundReplyAsync
    C->>R: GET, then DEL routing:out:{msgId}
    C->>C: command.HandleResponse / HandleError<br/>SetExecutionResult
```

There is no outbound work-queue envelope: the router writes the CALL onto the gateway's delivery list.
The router is keyed by protocol: `MedinillaGrpc` sends 2.0.1-specific commands through the
`ocpp2.0.1` router, `Ocpp16ConfigurationOperations` uses the `ocpp1.6` router, and
`IChargerCommandService` selects keyed `IChargerOperations` (and through it the router) from the
route's protocol for reset and transaction start/stop commands. Timeout and disconnect CALLERRORs
produced by the socket take the same work-queue path and close the audit row through the normal reply
handler.

## Per-socket sequencing

```mermaid
flowchart TD
    subgraph FromCharger["From charger: socket.queue.FromCharger(frame)"]
        FC["Charger frame"] --> FC1{"Kind"}
        FC1 -- CALL --> FC2{"Inbound lane free?"}
        FC2 -- yes --> FC3["Take lane; send to Core"]
        FC2 -- no --> FC4{"Buffered calls below InboundQueueLimit?"}
        FC4 -- yes --> FC5["Buffer in socket"]
        FC4 -- no --> FC6["Write CALLERROR GenericError<br/>Inbound queue full."]
        FC1 -- "CALLRESULT / CALLERROR" --> FC7{"Matches outbound in-flight id?"}
        FC7 -- yes --> FC8["Send reply to Core<br/>release next outbound CALL to charger"]
        FC7 -- no --> FC9["Log warning and drop"]
    end

    subgraph FromCore["From Core: socket.queue.FromCore(frame)"]
        GC["Core delivery"] --> GC1{"Kind"}
        GC1 -- CALL --> GC2{"Outbound lane free?"}
        GC2 -- yes --> GC3["Take lane; write CALL to charger"]
        GC2 -- no --> GC4["Buffer in socket, no limit"]
        GC1 -- "CALLRESULT / CALLERROR" --> GC5{"Matches inbound in-flight id?"}
        GC5 -- yes --> GC6["Release next inbound CALL to Core<br/>write reply to charger"]
        GC5 -- no --> GC7["Log warning and drop"]
    end
```

One CALL is in flight per direction on each socket. Inbound buffered calls are capped by
`Ocpp:Sequencing:InboundQueueLimit` (default 3); outbound buffered calls have no cap. Unparseable
frames and unknown message types pass through unchanged. Sequencing state is in memory in the gateway
socket, not in Redis.

## Connect, disconnect and timeouts

```mermaid
flowchart TD
    subgraph Connect
        C0["Authenticate, negotiate subprotocol"] --> C1["ConnectionRegistry.Register<br/>close superseded socket"]
        C1 --> C2["RedisChargerIngress.ConnectAsync<br/>SET medinilla.ocpp.route.{c}<br/>routingKey|connId|protocol TTL 90s"]
        C2 --> C3["GatewayRouteKeeper tracks route<br/>refresh every 30s while value is ours"]
        C2 --> C4["if authenticated, recheck now and every 5m<br/>start sweep loop"]
    end

    subgraph Disconnect
        D1["ChargerSocket.EndAsync"] --> D2["ConnectionRegistry.Remove"]
        D2 --> D3["queue.Close() -> apply<br/>CALLERROR Error contacting charging station<br/>for in-flight and queued outbound CALLs"]
        D3 --> D4["RedisChargerIngress.DisconnectAsync<br/>unregister route if value matches<br/>RPUSH work queue ClientDisconnect"]
        D4 --> D5["CoreMessageDispatcher -> OcppCommsHandler -><br/>router.HandleDisconnectAsync (no-op)"]
    end

    subgraph Sweep["Sweep every SweepInterval (default 5s)"]
        S1["queue.Sweep()"] --> S2{"Lane busy for CallTimeout (default 90s)?"}
        S2 -- inbound --> S3["clear inbound lane<br/>send next queued inbound CALL to Core"]
        S2 -- outbound --> S4["clear outbound lane<br/>send CALLERROR GenericError Timed out to Core<br/>write next queued outbound CALL"]
    end
```

- The gateway registers the route unconditionally on connect. `GatewayRouteKeeper` calls
  `IChargerRouteTable.RefreshAsync` every 30 seconds; `RefreshAsync` extends the TTL only when the
  stored value still equals the tracked route, and recreates the key only when the key is missing.
  `UnregisterAsync` deletes only a matching value.
- `ConnectionRegistry.Register` closes the existing latest socket of the charger with
  `Superseded by a new connection`. Deliveries are dropped unless the connection id matches the latest
  socket.
- Inbound lane timeout releases the next buffered inbound CALL; the timed-out inbound CALL gets no
  synthetic error from the socket. Outbound lane timeout and disconnect produce synthetic CALLERRORs
  with `GenericError` and `Timed out` or `Error contacting charging station`.
- A disconnect leaves the station's registration status unchanged. The route key expires after its
  90-second TTL if the gateway cannot remove it.

## Charger login and credential lookup

```mermaid
sequenceDiagram
    participant CS as Charger
    participant GW as Gateway host
    participant R as Redis
    participant C as Core

    CS->>GW: GET /ws/{clientIdentifier}<br/>Authorization: Basic ...
    GW->>GW: BasicChargerAuthenticator<br/>TLS, header identity, rate limit
    GW->>R: read medinilla.ocpp.credential.{c}
    alt cache hit
        R-->>GW: hash record (v, r)
    else miss or refresh
        GW->>R: RPUSH work queue<br/>QueuedMessageRequest(CredentialRequest)
        R-->>C: RedisWorkQueueWorker BLPOP
        C->>C: RedisCredentialRequestHandler<br/>read credential from database
        opt lookup Found
            C->>R: write credential cache
        end
        C->>R: RPUSH delivery list<br/>QueuedMessageResponse(CredentialReply)
        R-->>GW: RedisDeliveryReader completes tracker
    end
    GW->>GW: verify hash for current or pending key<br/>(cached mismatch or revoked does one refresh lookup)
    opt pending key matches
        GW->>R: RPUSH work queue<br/>QueuedMessageRequest(KeyLoginReport)
        Note over GW,C: gateway does not wait for promotion
        R-->>C: CoreMessageDispatcher -> KeyLoginReportHandler<br/>PromotePendingKeyAsync
        C->>R: write cache, publish disconnect broadcast
    end
    alt allowed
        GW-->>CS: 101 WebSocket upgrade
    else rejected, unknown or unavailable
        GW-->>CS: 400 / 401 / 403 / 404 / 429 / 503
    end
```

- The cache key is the Redis hash `medinilla.ocpp.credential.{c}` with fields `v` (version) and `r`
  (`ChargerCredentialRecord` protobuf), TTL `RedisTransportOptions.CredentialTtl` (default 10 minutes).
  Writes use a script that refuses to overwrite a stored version higher than the incoming version.
- A missed or refreshed lookup publishes `CredentialRequest { RequestId, Refresh }` on the work queue.
  Core answers on the requesting host's delivery list with `CredentialReply { RequestId, Status, Record }`.
  Waiters for the same charger share one request; at most 1,000 requests can be pending, and further
  requests return `Unavailable`. An unanswered request times out as `Unavailable`; the timeout is
  `RedisTransportOptions.CredentialRequestTimeout` (default 3 seconds). Unknown chargers are not cached.
- A cached mismatch or revoked record attempts one refresh lookup (rate limited per charger). Both
  OCPP 2.0.1 and OCPP 1.6 use the same path. `Gateway:AllowAnonymous` stores no key version and skips
  rechecks. A failed pending-key login report is logged and still allows the login.
- HTTP results: `400` for a non-WebSocket request or missing client identifier; `401` for
  missing/malformed credentials, wrong identity, wrong password or revoked credential; `404` for
  unknown charger after a well-formed Basic header; `403` for plain HTTP without
  `Gateway:AllowInsecureTransport`; `429` for rate limits; `503` when the credential source is
  unavailable. A WebSocket request with no common subprotocol is upgraded and closed with `ProtocolError`
  (1002) before a session or route exists.
- The monolith reads credentials directly from PostgreSQL through `DatabaseChargerCredentialSource` and
  promotes pending-key logins directly through `DatabaseChargerCredentialLoginReporter`.
- Status codes, rate limits, cache script details and failure modes are in
  [Charger Authentication](./documentation/charger-authentication.md).

## Key rotation and credential broadcasts (OCPP 1.6)

```mermaid
sequenceDiagram
    participant G as gRPC caller
    participant O as Ocpp16ConfigurationOperations
    participant C as Core
    participant R as Redis
    participant GW as Gateway host
    participant CS as Charger

    G->>O: RotateAuthorizationKey(client_identifier, replace_pending)
    O->>C: router.EnsureReachableAsync (ocpp1.6)
    alt not connected or protocol differs
        O-->>G: error, pending unchanged
    else reachable
        O->>C: StartRotationAsync (pending key, Version + 1)
        C->>R: write credential cache, no disconnect
        O->>C: SubmitCallAsync ChangeConfiguration<br/>AuthorizationKey = 40 hex characters
        C->>R: RPUSH delivery list (CALL)
        R-->>GW: delivery
        GW->>CS: CALL ChangeConfiguration
    end
    alt submit throws ChargerNotConnected or OcppProtocolNotSupported
        O->>C: CancelPendingRotationAsync (clear pending, Version + 1)
        C->>R: write cache, no disconnect
    else reply Accepted
        CS->>GW: CALLRESULT Accepted
        GW->>R: RPUSH work queue
        R-->>C: ChangeConfigurationCommand -> AcceptRotationAsync
        C->>C: pending becomes current, Version + 1
        C->>R: write cache, publish disconnect KeyVersion
        R-->>GW: close sockets with older key version
    else reply Rejected or NotSupported
        CS->>GW: CALLRESULT Rejected / NotSupported
        GW->>R: RPUSH work queue
        R-->>C: RejectRotationAsync (clear pending, Version + 1)
        C->>R: write cache, no disconnect
    else RebootRequired, unknown, unreadable, CALLERROR or no reply
        Note over CS,C: pending key stays, both keys keep working
    else login with pending key
        CS->>GW: WebSocket login with pending key
        GW->>R: RPUSH work queue(KeyLoginReport)
        R-->>C: PromotePendingKeyAsync
        C->>R: write cache, publish disconnect KeyVersion
        R-->>GW: close sockets with older key version
    end
```

- `RotateAuthorizationKey` is the only OCPP command that changes the OCPP 1.6 `AuthorizationKey`;
  `ChangeConfiguration` refuses that key in any casing. There is no rotation call for OCPP 2.0.1.
- Starting, accepting, rejecting, cancelling or promoting a rotation calls
  `IChargerCredentialNotifier.ChangedAsync`. In the split deployment
  `RedisChargerCredentialNotifier` writes the credential cache and, when `disconnect` is true,
  publishes `ChargerCredentialDisconnect { ClientIdentifier, Revoked, KeyVersion }` on
  `medinilla.ocpp.credential.disconnect`.
- `RedisCredentialDisconnectSubscriber` in every gateway closes sockets through
  `IChargerConnections.CloseAsync`: a revoke closes all sockets with `Credential revoked`; a password
  change, accept or promotion closes sockets whose stored key version is lower or absent with
  `Credential changed`. Sockets at the same or higher key version stay open; a non-revoke broadcast
  with `KeyVersion <= 0` closes all sockets. A rotation start, reject or cancel does not disconnect
  sockets. In the monolith `GatewayChargerCredentialNotifier` closes local sockets directly.
- Live authenticated sockets recheck the credential source after connecting and every 5 minutes. An
  unavailable source keeps the connection; an unknown record closes it with
  `Credential no longer exists`, a revoked record with `Credential revoked`, and a record whose current
  and pending key versions both differ from the logged-in version with `Credential changed`. A
  non-revoked record with a lower `Version` is ignored.
- Detailed rotation outcomes and login handling are in
  [Charger Authentication](./documentation/charger-authentication.md#key-rotation-ocpp-16).

## Backend layers

```mermaid
flowchart TD
    subgraph Gateway["Gateway host: Medinilla.Core.WebApi"]
        AUTH["BasicChargerAuthenticator"]
        WS["ChargerSocket<br/>IOcppMessageQueue = OcppJMessageQueue"]
        ING["IChargerIngress<br/>RedisChargerIngress"]
        CONN["IChargerConnections<br/>ConnectionRegistry"]
        GK["GatewayRouteKeeper"]
        RDR["RedisDeliveryWorker<br/>RedisDeliveryReader"]
        CSRC["IChargerCredentialSource<br/>RedisChargerCredentialSource"]
        CREP["IChargerCredentialLoginReporter<br/>RedisChargerCredentialLoginReporter"]
        CREAD["IChargerCredentialCacheReader<br/>RedisChargerCredentialCache"]
        RTGW["IChargerRouteTable<br/>RedisChargerRouteTable"]
        DS["RedisCredentialDisconnectSubscriber"]
    end

    subgraph Core["Core.Service host (split Redis)"]
        WQ["RedisWorkQueueWorker"]
        DISP["CoreMessageDispatcher"]
        REQ["RedisCredentialRequestHandler"]
        KEYLOGIN["KeyLoginReportHandler"]
        COMMS["OcppCommsHandler"]
        ROT["IChargerProvisioningService /<br/>IChargerCredentialRotationService<br/>ChargerProvisioningService"]
        O16OPS["IOcpp16ConfigurationOperations<br/>Ocpp16ConfigurationOperations"]
        ROUTER["IOcppCallRouter keyed<br/>OcppCallRouter"]
        EXEC["ICommandExecutionService"]
        RTBL["BaseOcppRoutingTable<br/>RedisRoutingTable"]
        RTCORE["IChargerRouteTable<br/>RedisChargerRouteTable"]
        TRANS["IChargerTransport<br/>ChargerTransport"]
        NOTIFY["IChargerCredentialNotifier<br/>RedisChargerCredentialNotifier"]
        CWRITE["IChargerCredentialCacheWriter<br/>RedisChargerCredentialCache"]
        BDISC["ICredentialDisconnectBroadcaster<br/>RedisCredentialDisconnectBroadcaster"]
        EVP["IChargerEventPublisher<br/>RedisChargerEventPublisher"]
        GRPC["MedinillaGrpc / Ocpp16Grpc"]
        PROVGRPC["ProvisioningGrpc"]
    end

    subgraph Messaging["Messaging and Redis"]
        PUB["IMessagePublisher<br/>RedisSender RPUSH"]
        RECV["IReceiver<br/>RedisReceiver BLPOP"]
        KEY1[("medinilla.ocpp.route.{c}")]
        KEY2[("routing:out:{msgId}")]
        KEY3[("medinilla.ocpp.credential.{c}")]
        CH1[/"medinilla.ocpp.credential.disconnect"/]
        LIST1[["work queue<br/>medinilla.core.request"]]
        LIST2[["delivery list<br/>medinilla.ws.{instanceId}.response"]]
        STREAM[["event stream<br/>medinilla:{webhooks}:events"]]
    end

    AUTH --> CSRC
    AUTH --> CREP
    WS --> ING
    WS --> CONN
    WS --> CSRC
    RDR --> CONN
    RDR --> RECV
    ING --> RTGW
    ING --> GK
    ING --> PUB
    GK --> RTGW
    CSRC --> CREAD
    CSRC --> PUB
    CREP --> PUB
    DS --> CONN
    RTGW --- KEY1

    WQ --> DISP
    WQ --> RECV
    RECV -->|"BLPOP"| LIST1
    RECV -->|"BLPOP"| LIST2
    DISP --> REQ
    DISP --> KEYLOGIN
    DISP --> COMMS
    KEYLOGIN --> ROT
    COMMS --> ROUTER
    REQ --> CWRITE
    REQ --> PUB
    ROT --> NOTIFY
    NOTIFY --> CWRITE
    NOTIFY --> BDISC
    ROUTER --> RTBL
    ROUTER --> RTCORE
    ROUTER --> TRANS
    ROUTER --> EXEC
    TRANS --> PUB
    PUB -->|"work queue"| LIST1
    PUB -->|"delivery list"| LIST2
    RTCORE --- KEY1
    RTBL --- KEY2
    CREAD --- KEY3
    CWRITE --- KEY3
    BDISC -.-> CH1
    CH1 -.-> DS
    EVP --> STREAM
    GRPC --> ROUTER
    GRPC --> O16OPS
    O16OPS --> ROUTER
    O16OPS --> ROT
    PROVGRPC --> ROT
```

The monolith replaces the Redis pieces with `InProcessChargerIngress`, `InProcessChargerTransport`,
`InMemoryChargerRouteTable`, `InMemoryRoutingTable`, `DatabaseChargerCredentialSource`,
`DatabaseChargerCredentialLoginReporter`, `GatewayChargerCredentialNotifier` and
`InMemoryEventChannel`; it has no work-queue worker, delivery worker or Redis connection, and
`InProcessChargerIngress` invokes the keyed router directly. See
[Transport](./documentation/transport.md), [Gateway](./documentation/gateway.md) and
[Charger Authentication](./documentation/charger-authentication.md).
