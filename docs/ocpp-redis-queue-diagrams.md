# OCPP Redis queue refactor: diagrams

These diagrams go with `ocpp-redis-queue-refactor-plan.md` and
`ocpp-redis-queue-parallel-plan.md`.

## Components and Redis keys

```mermaid
flowchart LR
    CS["Charger"] <-->|WebSocket| WA["WebApi<br/>opaque relay"]

    subgraph Redis
        ING[["ingress LIST"]]
        DEL[["delivery LIST<br/>per WebApi instance"]]
        LOC[("medinilla.ocpp.location.{c}<br/>routingKey|connId|connectedAt")]
        OUTC[["medinilla.ocpp.out.{c}"]]
        READY[["medinilla.ocpp.ready"]]
        AIN[("medinilla.ocpp.active.in.{c}")]
        AOUT[("medinilla.ocpp.active.out.{c}")]
    end

    WA -->|"OcppFrame / ClientConnect / ClientDisconnect<br/>+ routingKey, connId, connectedAt"| ING
    DEL -->|"OcppFrame + ConnectionIdentifier"| WA

    subgraph Core["Core.Service process"]
        LOOP["Consumer loop<br/>BLPOP ingress + ready<br/>alternating order"]
        ROUTER["OcppCallRouter"]
        SWEEP["Timeout sweeper<br/>every 10s"]
        GRPC["MedinillaGrpc"]
    end

    ING --> LOOP
    READY --> LOOP
    LOOP -->|Task.Run| ROUTER
    GRPC -->|SubmitCallAsync| ROUTER
    ROUTER --> OUTC
    ROUTER --> READY
    ROUTER --> AIN
    ROUTER --> AOUT
    ROUTER -->|observe / get| LOC
    ROUTER -->|SendAsync| DEL
    SWEEP --> AIN
    SWEEP --> AOUT
    SWEEP --> READY
```

## Inbound CALL (charger to CSMS)

```mermaid
sequenceDiagram
    participant CS as Charger
    participant WA as WebApi
    participant R as Redis
    participant C as Core router

    CS->>WA: CALL
    WA->>R: RPUSH ingress (OcppFrame, connectionId, routingKey)
    R-->>C: BLPOP
    C->>R: SET active.in.{c} msgId|connId NX PX 100s
    alt key already held
        C->>R: RPUSH delivery (CALLERROR GenericError)
    else key set
        C->>C: run action, serialize reply
        C->>R: RPUSH delivery (CALLRESULT)
        alt send succeeded
            C->>R: compare-and-clear active.in.{c}
        else send threw
            Note over C,R: keep key, TTL releases it
        end
    end
    R-->>WA: delivery
    WA->>WA: drop if connectionId differs
    WA->>CS: reply
```

## Outbound CALL (CSMS to charger)

```mermaid
sequenceDiagram
    participant G as gRPC client
    participant C as Core router
    participant R as Redis
    participant WA as WebApi
    participant CS as Charger

    G->>C: SubmitCallAsync
    C->>R: GET location
    alt not connected
        C-->>G: ChargerNotConnected error
    else connected
        C->>C: RegisterExecution
        C->>R: MULTI: RPUSH out.{c}, RPUSH out.ready c
        C-->>G: accepted
    end

    R-->>C: BLPOP out.ready returns c
    C->>R: GET location (none: stop, queue kept)
    C->>R: SET active.out.{c} claim|connId NX PX 100s
    alt claim failed
        Note over C: drop c, holder re-signals on release
    else claimed
        C->>R: LPOP out.{c}
        alt list empty
            C->>R: release (clear, then re-check LLEN)
        else got CALL
            C->>R: swap claim for msgId|connId (if still claim)
            C->>R: SET routing.out.{msgId} action
            C->>R: RPUSH delivery (CALL)
            R-->>WA: delivery
            WA->>CS: CALL
            CS->>WA: CALLRESULT
            WA->>R: RPUSH ingress
            R-->>C: BLPOP
            C->>R: GET active.out.{c}, match msgId and connId
            C->>C: run command reply handler
            C->>R: compare-and-clear active.out.{c}
            C->>R: if LLEN out.{c} > 0, RPUSH out.ready c
        end
    end
```

## Outbound claim and release

```mermaid
flowchart TD
    A["Pop c from out.ready"] --> B{"Location exists?"}
    B -- no --> X["Stop. Queue kept until ClientConnect."]
    B -- yes --> C{"SET active.out NX<br/>claim|connId"}
    C -- fail --> Y["Drop c. Holder re-signals."]
    C -- ok --> D["LPOP out.{c}"]
    D -- empty --> R["Release"]
    D -- call --> E["Swap claim for msgId|connId<br/>only if still claim"]
    E --> F["Dispatch CALL"]
    F -- send failed --> G["Settle execution as failed"] --> R
    F -- sent --> H["Wait for reply, timeout or disconnect"] --> R
    R --> R1{"Compare-and-clear<br/>matched?"}
    R1 -- no --> Z["Do nothing. Newer work owns the key."]
    R1 -- yes --> R2{"LLEN out.{c} > 0?"}
    R2 -- yes --> R3["RPUSH out.ready c"]
    R2 -- no --> Done["Done"]
```

## Connect, disconnect and timeouts

```mermaid
flowchart TD
    subgraph Connect
        C1["ClientConnect or frame<br/>c, routingKey, connId, connectedAt"] --> C1b{"Location<br/>new or newer?"}
        C1b -- "older" --> C1x["Ignore"]
        C1b -- "same connection" --> C2
        C1b -- "new or newer" --> C1c["Save location<br/>fail CALLs held by other connections"] --> C2["RPUSH out.ready c"]
    end

    subgraph Disconnect
        D1["ClientDisconnect c, connId"] --> D2["Clear active.in and active.out<br/>only where stored connId matches"]
        D2 --> D3["Settle a cleared outbound CALL as failed"]
        D3 --> D4{"Removed own location<br/>or none exists?"}
        D4 -- yes --> D5["Un-boot charger"]
        D4 -- no --> D6["Keep boot state. Newer session is live."]
    end

    subgraph Sweep["Sweep every 10s"]
        S1["SCAN active keys"] --> S2{"Age over 90s?"}
        S2 -- yes --> S3["Compare-and-clear"]
        S3 -- cleared outbound --> S4["Settle as Timed out<br/>remove routing.out, never replay"]
        S1 --> S5["SCAN out.{c} with items and no active.out"]
        S5 --> S6["RPUSH out.ready c"]
    end
```

## Backend layers

```mermaid
flowchart TD
    subgraph WebApi["Medinilla.Core.WebApi"]
        WS["ChargerSocket"] --> PUBW["RedisChargerIngress"]
        WS --> REG["ConnectionRegistry"]
        DELIV["RedisDeliveryReader"] --> REG
    end

    subgraph Core
        LOOP["RedisIngressWorker<br/>single loop"] --> SRC["ICoreMessageSource"]
        LOOP --> DISP["CoreMessageDispatcher"] --> ROUTER["OcppCallRouter"]
        SWEEP["OcppCallTimeoutSweeper"] --> SEQ
        ROUTER --> SEQ["IOcppCallSequencer<br/>OcppCallSequencer: claim and release"]
        ROUTER --> LOCS["IChargerLocationStore"]
        ROUTER --> TRANS["ChargerTransport"] --> PUBC["IMessagePublisher"]
        SEQ --> STATE["ICallStateStore"]
        SEQ --> QUEUE["IOutboundCallQueue"]
        EVT["IChargerEventPublisher"]
    end

    subgraph Swap["Queues: swappable, picked by one DI call per host"]
        Q1["RedisSender"]
        Q2["RedisDeliveryReader"]
        Q3["RedisCoreMessageSource"]
        Q4["RedisOutboundCallQueue"]
        Q5["RedisChargerEventPublisher"]
    end

    subgraph State["State: Redis"]
        S1["RedisCallStateStore"]
        S2["RedisChargerLocationStore"]
    end

    PUBW -.-> Q1
    DELIV -.-> Q2
    SRC -.-> Q3
    QUEUE -.-> Q4
    EVT -.-> Q5
    STATE -.-> S1
    LOCS -.-> S2
```

## Parallel work plan

```mermaid
flowchart LR
    M0["M0 contracts and stubs<br/>Claude, on feat/ocpp-queue-refactor"]
    A["Stream A<br/>Redis implementation"]
    B["Stream B<br/>Core routing and timeouts"]
    C["Stream C<br/>WebApi relay"]
    D["Stream D<br/>Core.Service host"]
    I["Integration<br/>merge, build, test, fix, review"]
    M6["M6 verification and cutover"]

    M0 --> A & B & C & D
    A & B & C & D --> I --> M6
```
