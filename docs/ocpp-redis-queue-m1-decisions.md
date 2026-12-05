# OCPP Redis queue — M1 decisions

Analysis only. Plan: `docs/ocpp-redis-queue-refactor-plan.md`. Nothing here is implemented.

## 1. Contract check

### Existing envelope

| Requirement | Evidence | Verdict |
| --- | --- | --- |
| `OcppFrame` exists | `src/Medinilla.Core.SharedContracts/comms/CommunicationMessage.proto:13` (value 3) | OK |
| `ClientDisconnect` exists | `CommunicationMessage.proto:10` (value 2) | OK |
| `ConnectionIdentifier` exists | `CommunicationMessage.proto:23` (field 4, on `Comms`) | OK |
| Legacy numbers 0/1/2 retained | `CommunicationMessage.proto:8-10` | OK |
| No promoted flag / sequencing DTOs | `Comms` has only 4 fields (`CommunicationMessage.proto:16-24`); `QueuedMessageRequest/Response` are the only other comms messages (`QueuedMessage.proto:9-19`); no `Promoted`/`Sequence` symbol in `Medinilla.Core.SharedContracts` | OK |

`OcppFrame` needs no new DTO: the envelope already carries `MessageType` plus raw `Payload`, so CALL/CALLRESULT/CALLERROR stay opaque bytes.

### Legacy producers/consumers and `ConnectionIdentifier` gaps

Production:

- `WebSocketDigestionService.GetMessageHeader` maps wire CALL → `OcppRequest` and CALLRESULT/CALLERROR → `OcppResponse` (`src/Medinilla.Core.WebApi/Services/WebSocketDigestionService.cs:139-143`).
- `DrainInbound` publishes `OcppRequest` (`WebSocketDigestionService.cs:250-255`).
- `ProcessMessageInbound` republishes `header.Type`, i.e. the legacy enum (`WebSocketDigestionService.cs:366-371`).
- `InterfaceCommunication` produces `OcppResponse` for replies (`src/Medinilla.Core.Service/Communication/InterfaceCommunication.cs:86-91`).
- `OcppRequestDispatcher` produces `OcppRequest` (`src/Medinilla.Core.Service/Communication/OcppRequestDispatcher.cs:19-24`).

Consumption:

- `InterfaceCommunication.RunEvent` switches only on `OcppRequest`/`OcppResponse`; the switch has no `OcppFrame` case and no default, so an `OcppFrame` is silently dropped (`InterfaceCommunication.cs:44-60`).
- `WebSocketDigestionService.OnComms`/`ProcessMessageInbound` branch on `OcppResponse`/`OcppRequest` (`WebSocketDigestionService.cs:295-323,345-357`).
- `RedisSubscriptionReceiver` fans out by `response.ClientIdentifier` only and never reads `response.Payload.ConnectionIdentifier` (`src/Medinilla.RealTime/Redis/RedisSubscriptionReceiver.cs:80`).
- Tests still assert legacy types: `Medinilla.Core.WebApi.Tests/WebSocketDigestionServiceShould.cs:177,181,602`; `Medinilla.Core.Service.Tests/CoreInterfaceCommunicationShould.cs:125,148,156,174,190,224`; `Medinilla.Core.Service.Tests/OcppRequestDispatcherShould.cs:87`; `Medinilla.RealTime.Tests/RedisSubscriptionReceiverShould.cs:52`.

`ClientDisconnect` is declared but has no producer anywhere in `src/` (only the consumer at `InterfaceCommunication.cs:55-58`). WebApi teardown instead unsubscribes/unregisters (`WebSocketDigestionService.cs:395-401,521`).

`ConnectionIdentifier` is never assigned in `src/` (no `.cs` match; only the proto). Specifically:

- WebApi builds envelopes without it (`WebSocketDigestionService.cs:260-269,366-371`).
- Core replies without it (`InterfaceCommunication.cs:86-91`).
- Outbound submissions without it (`OcppRequestDispatcher.cs:19-24`).
- Disconnect handling takes only `clientIdentifier` (`InterfaceCommunication.cs:55-58,107-114`); a stale disconnect therefore sets `Booted = false` on a live charger (`src/Medillina.Core/v1/Services/ChargingStationBooting.cs:157-162`).
- The routing value is only the response-queue name, not a connection identity (`src/Medinilla.RealTime/Redis/RedisWebSocketRoutingTable.cs:29,77-78`), so Core cannot tag an outbound CALL with the current connection.

### What M2–M4 need

**No proto change is required.** Two concrete non-proto changes are:

1. **Populate `ConnectionIdentifier` on every envelope** (inbound frames, replies, disconnects) and have `OnComms` drop a delivery whose identifier does not equal `_connectionId` (`WebSocketDigestionService.cs:24`) while accepting empty for drained legacy traffic (`CommunicationMessage.proto:21-22`). This lets a WebApi instance skip a stale socket without a contract change.
2. **Disconnect must carry and check the connection identity.** Extend the Core disconnect path (and the routing lookup) so a stale close cannot un-boot a newer session; `RedisWebSocketRoutingTable.UnregisterAsync` already demonstrates the connection-scoped pattern (`RedisWebSocketRoutingTable.cs:53-61`). If outbound CALLs must be tagged, the routing value needs a `queue|connectionId` shape (or a record-returning lookup) — a value-format change, not a proto one.

Caveat: a reply uses the `ResponseQueue` captured at ingress time (`QueuedMessageRequest.ResponseQueue`, `QueuedMessage.proto:11`, read at `InterfaceCommunication.cs:51`, sent at `:99`). If the charger reconnects to another instance between CALL and reply, the reply goes to the old queue and is dropped (`RedisSubscriptionReceiver.cs:80-84`). `ConnectionIdentifier` does **not** fix that; resolving the current queue at publish time would, or accept the drop and let the charger retry.

Cutover: because `OcppFrame` falls through `InterfaceCommunication`'s switch silently, producers must not start emitting `OcppFrame` before the Core consumer handles it.

## 2. Open decisions

### 2.1 Duplicate inbound CALLs

**Question:** When a charger retries a CALL with the same message ID while the first attempt is still executing, reject it or coalesce it?

**Options:**
- Reject with CALLERROR while `active:in` is held (plan as written).
- Coalesce by message ID and replay the eventual reply.
- Reject only if execution has not started.

**Recommendation:** Reject. OCPP 2.0.1 forbids a second CALL before the first completes, several actions have side effects (boot/webhook emission at `ChargingStationBooting.cs:149-152`; transaction sequencing), and coalescing would need a stored-reply/message-ID DTO that does not exist. Note this changes current behaviour: WebApi currently buffers and later processes a second inbound CALL (`WebSocketDigestionService.cs:354-356`). The charger will see a failure even if the first execution succeeds; that is the accepted trade-off.

**Status:** Pending owner approval.

### 2.2 Ordering

**Question:** Must ingress frames from one socket be processed in arrival order?

**Options:**
- `Task.Run` per frame, unordered (plan, `InterfaceCommunication.cs:50`).
- Per-connection serial chain in Core.
- Global sequential processing.

**Recommendation:** Keep unordered `Task.Run` for M2–M4 (the plan explicitly bans a new scheduling abstraction, lines 119–120). The two OCPP directions are independent, and duplicate inbound CALLs are already decided atomically by `SET NX`. The residual hazard is disconnect vs. in-flight frame (a late frame can execute after the socket closed, and the reply is then undeliverable). Constrain it by making disconnect cleanup connection-scoped and idempotent; add per-connection serialization in M5 only if tests show harm.

**Status:** Pending owner approval.

### 2.3 Worker crashes

**Question:** Is at-most-once dispatch acceptable, or must a CALL survive a crash between `LPOP` and `SendAsync`?

**Options:**
- At-most-once: `LPOP` then dispatch; a crash loses the CALL.
- `LMOVE` into a per-worker processing LIST with startup recovery.
- Leave the CALL in `out:{charger}` until its reply (re-dispatch risk).

**Recommendation:** At-most-once for M2–M4. Every command already records an execution row before dispatch (`src/Medillina.Core/v1/OcppCallRouter.cs:158`, `src/Medillina.Core/v1/Services/CommandExecutionService.cs:22-40`), so a lost CALL is observable as an unfinished execution rather than silent. `LMOVE` recovery also introduces a new stuck-key class and needs worker identity; defer it to M5 unless the owner requires delivery guarantees.

**Status:** Pending owner approval.

### 2.4 TTL length

**Question:** How long may an active key live before it expires?

**Options:**
- 100 s.
- 30 s.
- 300 s.

**Recommendation:** 100 s for both directions, as a constant. It matches the existing outbound command-routing row (`src/Medinilla.Core.Service/Communication/RedisRoutingTable.cs:23`); the socket-liveness key is 60 s (`RedisWebSocketRoutingTable.cs:13`). Run a deterministic deadline at 90 s (M5), leaving 10 s of margin so a live CALL is settled before the key silently expires. Confirm no inbound action can legitimately exceed 90 s; no handler timeout exists today (`CommandExecutionService.cs:42-60` only records completion).

**Status:** Pending owner approval.

### 2.5 Timeouts

**Question:** How is a CALL that never completes settled?

**Options:**
- TTL only (passive).
- Periodic sweep (e.g. every 10 s) using `PTTL`, compare-and-clear, settle the execution, re-signal ready.
- A timer task per dispatched CALL.

**Recommendation:** Periodic sweep in M5. With a fixed TTL, `PTTL` on `active:out:{charger}` gives the elapsed time without changing the value format. Then compare-and-clear, record a failed execution (`CommandExecutionService.cs:42-60`), and re-push ready if `LLEN > 0`. Never replay the timed-out CALL: a late reply cannot clear newer work (compare-and-clear), and `DispatchCommandReplyAsync` matches only by message ID today (`OcppCallRouter.cs:126-147`), so it will log "not present". Per-CALL timers do not survive a crash; passive TTL strands queued work (see 3.1).

**Status:** Pending owner approval.

### 2.6 Reconnects

**Question:** On reconnect, are a charger's waiting outbound CALLs discarded or retained?

**Options:**
- Discard all outbound work for the charger.
- Retain `out:{charger}`, drop only the active outbound CALL, and re-signal ready.
- Retain the active CALL too.

**Recommendation:** Retain. Payloads are socket-independent and routing is by client ID (`OcppRequestDispatcher.cs:16-17`); teardown is already connection-scoped (`RedisWebSocketRoutingTable.cs:53-61`, `RedisSubscriptionReceiver.cs:43-48`). Retaining the active CALL would wait on a reply that can only come from the dead socket. On a connection event: clear `active:*` only when the stored `connectionId` matches, and if `LLEN out:{charger} > 0` push `out:ready`. Also push ready when a **new** connection registers with a non-empty outbound list; otherwise CALLs queued while the charger was offline are never re-signalled. Do not replay an inbound handler whose reply went to the old socket.

**Status:** Pending owner approval.

### 2.7 Publication failures

**Question:** When is a handoff to WebApi considered settled?

**Options:**
- A completed `ISender.SendAsync` (durable `RPUSH` into the delivery LIST) is delivery; clear afterwards.
- Never clear early; always let the TTL decide.
- Retry until success.

**Recommendation:** Treat a completed `SendAsync` as the handoff point: `RedisSender.SendAsync` returns only after Redis accepted the `RPUSH` (`src/Medinilla.RealTime/Redis/RedisQueue.cs:17-20`). Clear `active:in` after it returns, and **do not** clear when it throws (plan lines 156–157) — the reply was not handed off, so the TTL releases the slot. For outbound, a failed send follows the existing failure path: settle the execution with "Error contacting charging station" and do not requeue (`OcppCallRouter.cs:161-167`), because a retry can duplicate a CALL. No command/Lua is proposed.

**Status:** Pending owner approval.

## 3. Selection behavior check

### 3.1 Outbound: a real lost wake-up in the empty-list path

Plan step 3 says "release the claim and stop" (line 93) without re-checking the list. Interleaving (two Core replicas, or one worker and a concurrent enqueue):

1. Worker S claims `active:out:A`, then `LPOP out:A` returns empty at t0.
2. Enqueue E does `RPUSH out:A A2` at t1 and `RPUSH out:ready A` at t2.
3. Worker B `BLPOP`s `A` at t3, tries the claim, fails (S still holds it), and drops the ID.
4. S clears the claim at t4 and stops; it never checks `LLEN`.

Result: `out:A` holds `A2`, `out:ready` is empty, and no active key exists. `A2` is dispatched only by a future enqueue, a reconnect push, or a reconciler. **Fix:** the empty-list path must use the same release routine as step 1/2 — clear the claim, then if `LLEN out:{charger} > 0` push ready.

### 3.2 Outbound: the enqueue pair is not atomic across a crash

`RPUSH out:{charger}` then `RPUSH out:ready` (line 85) is two commands. If the process dies between them, the CALL is in the list but no ID is ever ready, and there is no active key to expire. The plan's "no wake-up is lost" claim (line 102) therefore holds for live concurrent enqueue/release, not for a crash between the two pushes. **Fix (no Lua):** an M5 reconciler that `SCAN`s `out:*`, and for each non-empty list with no active key pushes `out:ready` (duplicate IDs are explicitly harmless, line 43). Reverse ordering does not help: ready-first can be consumed against an empty list.

### 3.3 Outbound: claim-failure drop plus passive TTL expiry

Sequence:

1. `A1` is dispatched and holds `active:out:A`.
2. `A2` is enqueued and its ready ID is popped.
3. The claim fails, so the ID is dropped (line 92).
4. `A1` never gets a reply (socket died / reply lost); no release runs.
5. The TTL deletes the key passively.

`out:A` still holds `A2` and nothing re-signals. The plan calls the TTL a backstop (line 131), but expiry is passive and does not push ready. The same reconciler from 3.2 fixes it; reconnect handling must also re-push.

### 3.4 Outbound: claim value vs. final value

Step 2 writes a placeholder claim, step 4 overwrites it with `messageId|connectionId` unconditionally (lines 91–95). If the TTL is shorter than the claim→overwrite gap (or the process pauses), another worker can claim the same charger and both may `LPOP`/dispatch, and step 4 can clobber the newer claim. Keep the TTL well above the gap (see 2.4) and include the `connectionId` in the placeholder so disconnect cleanup can still match it. This needs the routing lookup to expose the connection identity (section 1).

### 3.5 Outbound: release vs. enqueue is safe

Release does compare-and-clear, then `LLEN`, then possibly `RPUSH out:ready` (lines 99–100). Enqueue does `RPUSH` list, then `RPUSH` ready. Both interleavings are safe: if `LLEN` sees the new CALL it pushes ready (possibly duplicating the enqueue's push, harmless); if it sees zero, the enqueue's own ready push follows. The only holes are the crash window (3.2), the empty-list path (3.1), and passive expiry (3.3).

### 3.6 Inbound: reconnect produces a false duplicate

`SET NX` checks only whether `active:in:{charger}` exists; it does not compare the stored `connectionId` (lines 78–81). Interleaving: CALL `m1` arrives on conn1, the action starts; conn1 drops; conn2 retries `m1` two seconds later; `SET NX` fails because conn1's key is still live, so the retry gets CALLERROR even though conn1's reply can never be delivered. Reconnect cleanup must clear `active:in` only when the stored connection matches the disconnecting one (section 2.6), accepting the re-execution risk for a handler that is still running.

### 3.7 Inbound: publish-then-clear crash window

The plan clears the key after handing off the reply (lines 79–80). If the process dies after the delivery `RPUSH` but before the clear, the charger receives its reply, sends its next CALL, and that CALL is rejected until the TTL expires. Bounded by 2.4; document it as an accepted window.

### 3.8 Inbound: reply after reconnect is lost while the slot is cleared

`ProcessOcppAsync` sends to the `ResponseQueue` captured when the frame was read (`InterfaceCommunication.cs:51,99`). If the charger reconnected to another instance meanwhile, that queue has no subscriber and the reply is dropped (`RedisSubscriptionReceiver.cs:80-84`), yet `active:in` was cleared, so the charger's retry re-executes the action. `ConnectionIdentifier` cannot repair the captured queue; either resolve the current queue at publish time or accept the duplicate-execution risk.

### 3.9 BLPOP loop: minimal interface change

`IReceiver.ReceiveAsync` accepts one queue (`src/Medinilla.RealTime/IReceiver.cs:5`); `RedisReceiver` issues `ExecuteAsync(BLPOP, queue, "3")` and returns only `result[1]`, discarding which key fired (`RedisQueue.cs:45-49`). The single multi-key loop needs both keys and the winning key name.

Minimal change, no new connection or command:

- Add `Task<(string Key, byte[] Payload)?> ReceiveAsync(IReadOnlyList<string> queues, CancellationToken ct = default)` to `IReceiver`; keep or adapt the single-key overload used by `RedisSubscriptionReceiver` (`RedisSubscriptionReceiver.cs:60`).
- Implement it as one `ExecuteAsync("BLPOP", key1, key2, "<timeout>")` on the existing consumer multiplexer, returning `result[0]`/`result[1]`.
- The Core loop alternates key order per call (plan lines 125–126) and dispatches by the returned key.
- Keep exactly one such loop over the consumer multiplexer (`ServiceCollectionExtensions.cs:46-49`); the subscription receiver already owns its own multiplexer (`ServiceCollectionExtensions.cs:66-74`). No multiplexer is added.
