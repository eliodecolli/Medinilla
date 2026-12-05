# OCPP Redis queue refactor: parallel execution plan

## Status

This replaces the "Milestones" and "Implementation workflow" sections of
`ocpp-redis-queue-refactor-plan.md`. The design in that file still applies,
with the changes listed under "Approved decisions" below.

The work ships as one release. Nothing is released until M6 is done.

## Shape

```
M0  contracts and stubs (Claude, sequential)
 |
 +-- Stream A  Redis implementation          (worktree, agent)
 +-- Stream B  Core routing and timeouts     (worktree, agent)
 +-- Stream C  WebApi relay                  (worktree, agent)
 +-- Stream D  Core.Service host and wiring  (worktree, agent)
 |
I   integrate: merge, build, test, fix (Claude + fix agent)
 |
M6  cross-replica verification and docs (sequential)
```

Each stream codes against the M0 interfaces and touches only the files it owns.
The merge should then be close to mechanical.

## Approved decisions

These come from M1 (`ocpp-redis-queue-m1-decisions.md`) and its review.

- **Duplicate inbound CALL:** if `active:in` is held, reply with a CALLERROR
  (`GenericError`) and do not execute.
- **Ordering:** keep unordered `Task.Run` dispatch. There is no per-connection
  ordering.
- **Worker crash:** at-most-once. `LPOP` before dispatch. The execution row
  written at submit shows a lost CALL.
- **TTL:** active keys use a 100s TTL. The timeout deadline is 90s. The sweep
  runs every 10s.
- **Timeouts:** a periodic sweep settles stuck CALLs. Timed-out CALLs are never
  replayed.
- **Reconnect:** keep queued outbound CALLs. Drop the active one. Re-signal
  `out:ready` when the charger connects again.
- **Publication:** a completed `RPUSH` to the delivery list counts as handed
  off. If the send throws, do not clear `active:in`; the TTL releases it.
- **Fixes to the selection steps:**
  1. The empty-list path in the claim uses the normal release routine
     (compare-and-clear, then re-check `LLEN`).
  2. Enqueue sends both `RPUSH`es in one `MULTI`/`EXEC` with no conditions.
  3. Expired active keys are covered by the sweep and by the reconciler below.
  4. The placeholder claim is replaced only if it is still the stored value.
  5. Disconnect clears an active key only when its stored connection matches.
- **Disconnect un-boot:** un-boot a charger only if the routing table has no
  newer connection for it.
- **Stale replies:** an inbound reply still goes to the `ResponseQueue` that
  came with the frame. If the charger moved to another instance, the reply is
  lost. This is accepted.

## Global rules for every agent

- Model: `opencode run --model deepseek/deepseek-flash`.
- Edit only the files your stream owns (see the ownership table). You may read
  anything.
- Do not change M0 files. If a contract looks wrong or is missing something,
  write it down in `CONTRACT-ISSUES.md` at the worktree root and work around it
  with a stub. Claude decides at integration.
- Keep the projects you own building, and keep their tests passing, against M0.
  Other projects may break in your worktree. That is expected and gets fixed at
  integration.
- Do not delete, skip or loosen existing tests, except tests for code your
  stream removes. List every removed test in your final summary.
- No Lua. No new Redis connections or multiplexers.
- No docstrings. Add a comment only when it is needed. Write comments in short,
  plain English.
- Commit your work on your stream branch. Do not merge, rebase or push.
- End with a summary: files changed, tests added, removed or changed, test
  results, and open issues.

## M0: contracts and stubs (Claude)

Commit M0 directly on `feat/ocpp-queue-refactor`. The whole solution must build,
and every existing test must pass, after M0.

Old members stay in place and are marked `[Obsolete]`. They are removed at
integration, not by the streams.

### Shared contracts (`Medinilla.Core.SharedContracts`)

- `CommsMessageType.ClientConnect = 4`. WebApi publishes it after it registers
  a route.
- New `comms/QueuedOutboundCall.proto`: `MessageId`, `Action`, `Payload`
  (bytes). This is the item format stored in `out:{charger}`.
- Envelope rules, stated in the proto:
  - Ingress `Comms.MessageType` is one of `OcppFrame`, `ClientConnect` or
    `ClientDisconnect`.
  - `ConnectionIdentifier` is always set to the WebApi socket's `Guid`.
  - Delivery to WebApi uses `OcppFrame` with the target `ConnectionIdentifier`.
    WebApi drops any delivery whose ID is not its own.

### RealTime (`Medinilla.RealTime`)

- `IReceiver.ReceiveAnyAsync(IReadOnlyList<string> queues, CancellationToken)`
  returns `ReceivedMessage(string Queue, byte[] Payload)?`. The stub throws
  `NotImplementedException`.
- `IWebSocketRoutingTable.GetRouteAsync(string clientId, CancellationToken)`
  returns `ChargerRoute(string Queue, Guid ConnectionId)?`. The stored value
  becomes `queue|connectionId`. Mark `GetResponseQueueAsync` `[Obsolete]`.

### Core (`Medinilla.Core`)

New, under `Interfaces/Sequencing/`:

```csharp
public enum CallDirection { Inbound, Outbound }
public readonly record struct ActiveCall(string MessageId, string ConnectionId);
public sealed record OutboundCall(string MessageId, string Action, byte[] Payload);
public sealed record ChargerConnection(string ResponseQueue, string ConnectionId);
public sealed record IngressFrame(string ChargerId, string ConnectionId, string ResponseQueue, byte[] Payload);

public static class OcppSequencing
{
    public static readonly TimeSpan ActiveKeyTtl = TimeSpan.FromSeconds(100);
    public static readonly TimeSpan CallDeadline = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);
    // plus ReadyQueue, OutboundQueue(c) and ActiveKey(direction, c) key helpers
}

public interface IOcppCallSequencer
{
    Task<bool> TryActivateInboundAsync(string chargerId, ActiveCall call, CancellationToken ct = default);
    Task EnqueueOutboundAsync(string chargerId, OutboundCall call, CancellationToken ct = default);
    Task<OutboundCall?> TryClaimNextOutboundAsync(string chargerId, string connectionId, CancellationToken ct = default);
    Task<ActiveCall?> GetActiveAsync(CallDirection direction, string chargerId, CancellationToken ct = default);
    Task<bool> ReleaseAsync(CallDirection direction, string chargerId, ActiveCall expected, CancellationToken ct = default);
    Task SignalReadyAsync(string chargerId, CancellationToken ct = default);
    IAsyncEnumerable<(string ChargerId, ActiveCall Call, TimeSpan Age)> ScanActiveAsync(CallDirection direction, CancellationToken ct = default);
    IAsyncEnumerable<string> ScanStrandedOutboundAsync(CancellationToken ct = default);
}

public interface IChargerTransport
{
    Task<ChargerConnection?> LocateAsync(string chargerId, CancellationToken ct = default);
    Task SendAsync(string chargerId, ChargerConnection to, byte[] ocppFrame, CancellationToken ct = default);
}

public interface IOcppCallTimeoutSweeper
{
    Task SweepAsync(CancellationToken ct = default);
}
```

Required behaviour for `IOcppCallSequencer`, which Stream A implements and the
other streams rely on:

| Member | Behaviour |
|---|---|
| `TryActivateInboundAsync` | `SET active:in NX PX ttl`. True if set. |
| `EnqueueOutboundAsync` | `MULTI`: `RPUSH out:{c}` and `RPUSH out:ready c`. |
| `TryClaimNextOutboundAsync` | Steps 1–4 below. |
| `ReleaseAsync` | Compare-and-clear. For outbound, if it cleared and `LLEN > 0`, push ready. Returns true only if this call cleared the key. |
| `ScanActiveAsync` | `SCAN` over active keys. `Age` = `ActiveKeyTtl - PTTL`. |
| `ScanStrandedOutboundAsync` | Chargers whose `out:{c}` is non-empty and that have no `active:out`. |

`TryClaimNextOutboundAsync` steps:

1. `SET active:out NX PX` with the placeholder `claim:{guid}|{connectionId}`.
   If that fails, return null.
2. `LPOP out:{c}`.
3. If the list was empty, release the placeholder with the normal release
   routine and return null.
4. Otherwise, swap the placeholder for `messageId|connectionId` with a
   `Condition.StringEqual` transaction, and return the call.

Redis keys. Use the `OcppSequencing.ReadyQueue`, `OutboundQueue(c)` and
`ActiveKey(direction, c)` helpers; do not build these strings by hand.

| Key | Meaning |
|---|---|
| `medinilla.ocpp.out.{c}` | The charger's queued outbound CALLs |
| `medinilla.ocpp.out.ready` | Charger IDs that may have work |
| `medinilla.ocpp.active.in.{c}` | The charger's outstanding inbound CALL |
| `medinilla.ocpp.active.out.{c}` | Our outstanding CALL to the charger |

New `IOcppCallRouter` members. The old ones are marked `[Obsolete]`:

```csharp
Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default);
Task HandleConnectAsync(string chargerId, string connectionId, CancellationToken ct = default);
Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default);
Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default);
Task DispatchReadyAsync(string chargerId, CancellationToken ct = default);
```

Also in Core:

- Move `ChargerNotConnectedException` from Core.Service into
  `Medinilla.Core.v1.Exceptions` (next to the other Core exceptions), and update
  its usings.
- `IOcppRequestDispatcher` is marked `[Obsolete]`; `IChargerTransport` replaces
  it.

### Stubs

- New `OcppCallRouter` members throw `NotImplementedException`.
- `Medinilla.Core.Service/Sequencing/SequencingServiceCollectionExtensions.cs`:
  `AddOcppRedisSequencing(this IServiceCollection)` has an empty body.
- `Medinilla.Core/v1/OcppCallTimeoutSweeper.cs`: the stub throws.

**M0 exit:** the solution builds, all existing tests pass, and the user has
reviewed the contracts.

## Streams

All streams branch from the M0 commit on `feat/ocpp-queue-refactor`, each in its
own worktree:
`git worktree add ../medinilla-<x> -b feat/ocpp-queue-refactor-<x> feat/ocpp-queue-refactor`.
The main checkout stays on `feat/ocpp-queue-refactor`. Agents work only in their
worktree.

### Ownership

| Stream | Owns (edit) | Tests it runs |
|---|---|---|
| A | `Medinilla.RealTime/Redis/**`, `Medinilla.Core.Service/Sequencing/**` | `Medinilla.RealTime.Tests`, new `Medinilla.Core.Service.Tests/Sequencing/**` |
| B | `Medillina.Core/v1/OcppCallRouter.cs`, `Medillina.Core/v1/OcppCallTimeoutSweeper.cs`, `Medillina.Core/v1/Services/ChargingStationBooting.cs` (disconnect only) | `Medinilla.Core.Tests` (`OcppCallRouterShould`, new `OcppCallTimeoutSweeperShould`, `ChargingStationBootingShould`) |
| C | `Medinilla.Core.WebApi/**` | `Medinilla.Core.WebApi.Tests` |
| D | `Medinilla.Core.Service/**` except `Sequencing/**` | `Medinilla.Core.Service.Tests` except `Sequencing/**` |

Each stream also owns any new test files in its own test folders. DI
registration: Stream B owns `Medillina.Core/ServiceExtensions.cs`, and Stream D
owns `Medinilla.Core.Service/Program.cs`.

### Stream A: Redis implementation (old M2)

- `RedisReceiver.ReceiveAnyAsync`: one `ExecuteAsync("BLPOP", k1, k2, ..., "3")`
  on the existing consumer multiplexer. Return the key and the payload.
- `RedisWebSocketRoutingTable`: store `queue|connectionId`, implement
  `GetRouteAsync`, and keep `GetResponseQueueAsync` working by parsing the queue
  part.
- `RedisOcppCallSequencer : IOcppCallSequencer` in
  `Medinilla.Core.Service/Sequencing/`, built on the producer multiplexer. It
  follows the behaviour table and claim steps in M0 exactly. Use `ITransaction`
  only on per-charger keys.
- `AddOcppRedisSequencing` registers it as a singleton.
- Tests:
  - Unit tests with a mocked `IDatabase`, where practical.
  - Integration tests against real Redis, gated by the
    `MEDINILLA_REDIS_TEST_URI` environment variable and skipped when it is not
    set. Use `dev/docker-compose.yml` for Redis.
  - Integration tests must cover: two competing claimers on one charger, a
    blocked charger not blocking others, the empty-list re-signal, and the
    compare-and-clear mismatch.

### Stream B: Core routing and timeouts (old M3 and M5 logic)

Implement the new `IOcppCallRouter` members using `IOcppCallSequencer`,
`IChargerTransport`, the existing actions and commands, `BaseOcppRoutingTable`
and `ICommandExecutionService`.

- **`HandleFrameAsync`:** parse the frame.
  - CALL:
    1. `TryActivateInboundAsync`. If it fails, send a `GenericError` CALLERROR.
    2. Otherwise run the existing `HandleCall` logic and serialize the reply.
    3. `SendAsync` the reply to the frame's queue and connection.
    4. `ReleaseAsync`. If the send threw, do not release.
  - CALLRESULT or CALLERROR: `GetActiveAsync(Outbound)`. If both the message ID
    and the connection match, run the existing command reply handling, then
    `ReleaseAsync`. Otherwise log and drop it.
- **`SubmitCallAsync`:** `LocateAsync`. If the charger isn't connected, throw
  `ChargerNotConnectedException`. Then `RegisterExecution` and
  `EnqueueOutboundAsync`.
- **`DispatchReadyAsync`:**
  1. `LocateAsync`. If the charger isn't connected, return; the queue is kept.
  2. `TryClaimNextOutboundAsync`. If it returns null, return.
  3. Add the call to `BaseOcppRoutingTable` at dispatch time, not at submit
     time.
  4. `SendAsync`.
  5. If the send fails: settle the execution with "Error contacting charging
     station", remove the routing entry, and `ReleaseAsync`.
- **`HandleConnectAsync`:** `SignalReadyAsync`.
- **`HandleDisconnectAsync`:**
  - Release both active keys if they match `connectionId`. If an outbound key
    was released, settle that execution as failed.
  - Un-boot the charger only if `LocateAsync` returns no route, or a route with
    the same `connectionId`.
- **`OcppCallTimeoutSweeper.SweepAsync`:**
  - Active keys older than `CallDeadline`: `ReleaseAsync`. If it returned true
    and the key was outbound, settle the execution as "Timed out" and remove the
    routing entry. Never replay.
  - Then call `SignalReadyAsync` for every charger from
    `ScanStrandedOutboundAsync`.
- Register the sweeper in `ServiceExtensions`.
- Tests: mock `IOcppCallSequencer` and `IChargerTransport`. Cover every branch
  above, including the duplicate-CALL rejection, a reply on the wrong
  connection, a stale disconnect, and the sweeper settling only when
  `ReleaseAsync` returns true.

### Stream C: WebApi relay (old M4)

- Remove in-memory queues, active IDs, header parsing and vacuum tasks:
  `MessageQueue`, `MessageQueueFactory`, `IMessageQueue`, and the matching parts
  of `WebSocketDigestionService`.
- Ingress: publish every complete message as `OcppFrame`, with
  `ConnectionIdentifier = _connectionId`.
- After `RegisterAsync`, publish `ClientConnect`. On close, publish
  `ClientDisconnect` after `UnregisterAsync`. Both carry `_connectionId`.
- Delivery: write the payload to the socket only if `ConnectionIdentifier`
  equals `_connectionId`. Keep ordered writes under `_sendLock`.
- Keep the socket lifecycle, fragment assembly, route registration and the
  heartbeat refresh.
- Tests: update `WebSocketDigestionServiceShould` for the new behaviour. Remove
  tests only for removed sequencing logic, and list them.

### Stream D: Core.Service host and wiring

- `CoreInterfaceCommunication`: one loop calls
  `ReceiveAnyAsync([RequestQueue, "medinilla.ocpp.out.ready"])`, swapping the
  key order on every call. Dispatch each item with `Task.Run` in a new scope:
  - Ingress `OcppFrame` → `HandleFrameAsync`
  - `ClientConnect` → `HandleConnectAsync`
  - `ClientDisconnect` → `HandleDisconnectAsync`
  - A ready charger ID → `DispatchReadyAsync`

  Remove reply serialization from the host.
- `ChargerTransport : IChargerTransport` uses `GetRouteAsync` and `ISender`.
  `SendAsync` wraps the frame in `QueuedMessageResponse` with an `OcppFrame`
  `Comms` and the target `ConnectionIdentifier`.
- `MedinillaGrpc` calls `SubmitCallAsync` and catches the moved
  `ChargerNotConnectedException`. Keep the existing error mapping.
- Add a `BackgroundService` that calls `IOcppCallTimeoutSweeper.SweepAsync`
  every `SweepInterval`, in a new scope, and logs exceptions without dying.
- `Program.cs`: call `AddOcppRedisSequencing()`, register `ChargerTransport`
  and the sweeper host, and drop the `OcppRequestDispatcher` registration.
- Delete `OcppRequestDispatcher` and its tests.
- Tests: update `CoreInterfaceCommunicationShould` and `MedinillaGrpcShould`.
  Add tests for key alternation and for dispatch by message type.

## I: integration (Claude)

1. Read every stream's summary and `CONTRACT-ISSUES.md`. Settle each contract
   issue before merging.
2. On `feat/ocpp-queue-refactor`, merge the A, B, C and D branches in that order, and
   resolve any conflicts.
3. Remove the `[Obsolete]` members, the legacy enum handling, and the code that
   is no longer used.
4. Run `dotnet build src/Medinilla.sln` and `dotnet test src/Medinilla.sln`,
   with Redis up and `MEDINILLA_REDIS_TEST_URI` set.
5. If anything fails, run a fix agent with the exact errors and failing tests.
   It follows the global rules and may edit any file. It may not weaken tests.
   At most 3 rounds. After that, stop and report to the user.
6. Review the merged diff myself against this plan and the design doc. Send
   fixes back to a fresh agent with specific findings, then review again.
7. Stop for the user's review.

**Exit:** the build and tests are green, my review is done, and the user has
approved.

## M6: verification and cutover (sequential)

- Add real-Redis tests with two sequencer instances and two router instances
  running in parallel:
  - same-direction sequencing
  - crossed CALLs in both directions
  - blocked-charger skipping
  - duplicate inbound rejection
  - reply matching
  - reconnect cleanup
  - a lost-wake-up stress run (many enqueues and releases at once)
- Run the full test suite.
- Update the operational docs:
  - Redis keys
  - the TTL and deadline
  - at-most-once behaviour
  - the stale-reply limitation
- Cutover: drain old traffic and reconnect all sessions. Never run old and new
  hosts on the same traffic.

**Exit:** the verified behaviour and limitations are documented, and the user
approves the release.
