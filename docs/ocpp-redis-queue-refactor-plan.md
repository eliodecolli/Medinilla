# OCPP Redis queue refactor

## Status

Proposal for review, not an implementation specification approved for execution.
This revision replaces the fleet-wide scanned CALL LISTs with per-charger outbound
LISTs and a fleet-wide ready LIST, because selection must work without Lua
scripts.

## Goal

Move OCPP parsing, wire serialization, routing, and CALL sequencing into
`Medinilla.Core` through `OcppCallRouter`. Keep WebApi a replaceable WebSocket
bridge that forwards complete packets without interpreting OCPP.

Preserve one unanswered CALL per charger **per direction**. The two directions
are independent: a charger can send us a CALL while our CALL to it is outstanding.
Replies must not wait behind queued CALLs.

## Redis constraints

- **No Lua scripts.** Atomicity comes from single Redis commands (`SET NX PX`,
  `LPOP`, `RPUSH`, `LMOVE`) or StackExchange.Redis `ITransaction` conditions.
  Those transactions are optimistic: StackExchange.Redis issues `WATCH` on the
  involved keys and aborts at `EXEC` if anything modified them. Use them only on
  per-charger keys, where contention is near zero, never on a fleet-wide hot key.
- **Blocking commands stall their multiplexer.** A `ConnectionMultiplexer` sends
  every command over one connection, so a `BLPOP` delays all other commands on it
  until it returns.
- **No new connections.** Connection count is fixed per process and never grows
  with chargers or queues: per-charger state is keys, not connections. Core keeps
  exactly one blocking loop, on the existing consumer multiplexer, which issues a
  single multi-key `BLPOP <ingress> out:ready <timeout>`. All non-blocking commands
  (`SET NX PX`, `LPOP`, `RPUSH`, transactions) use the existing producer
  multiplexer.

## Redis layout

- **Existing shared ingress LIST:** raw WebApi frames and connection events.
- **One outbound LIST per charger** (`out:{charger}`): CSMS-initiated CALLs
  awaiting dispatch, in submission order.
- **One fleet-wide ready LIST** (`out:ready`): charger IDs that may have
  dispatchable outbound work. It holds IDs, not CALLs. Duplicate IDs are harmless.
- **Two active keys per charger** (`active:in:{charger}`, `active:out:{charger}`):
  the charger's one outstanding CALL in each direction. Each value is
  `messageId|connectionId`. Each key has a TTL.
- **Existing per-WebApi-instance delivery LISTs:** bytes destined for sockets
  owned by that instance.

There is no inbound CALL LIST, no scanned fleet-wide CALL LIST, and no promoted
work markers.

## Processing

### Ingress

WebApi assembles each complete WebSocket message and puts the unchanged bytes on
the shared ingress LIST as `OcppFrame`. Include the charger and connection
identities and the instance's reply address. Publish `ClientDisconnect` on close.

Any Core worker can consume an ingress item. The router:

- Handles a charger CALL directly (see *Inbound CALLs*).
- Handles a CALLRESULT or CALLERROR directly, correlating it with the charger's
  active outbound CALL and the existing command handler. It does not enqueue
  replies behind CALLs.
- Handles disconnects for the matching connection.

gRPC command submissions enter the charger's outbound LIST through the router.
Transport DTO mapping remains at the edge; OCPP payload and envelope
serialization belong in Core. Preserve immediate disconnected-charger errors.

### Inbound CALLs

OCPP 2.0.1 forbids a charger from sending a new CALL before its previous one is
answered or has timed out, so inbound CALLs are not queued.

1. `SET active:in:{charger} messageId|connectionId NX PX <ttl>`.
2. If the set succeeds, execute the action, serialize the reply, hand it to the
   originating connection's ordered delivery path, then compare-and-clear the key.
3. If the key is already held, reply with a CALLERROR without executing.

### Outbound CALLs

**Enqueue:** `RPUSH out:{charger} <call>`, then always `RPUSH out:ready <charger>`.

**Select** (the shared consumer loop):

1. The loop's multi-key `BLPOP` returns a charger ID from `out:ready`; this is the
   wake-up mechanism.
2. Claim the charger: `SET active:out:{charger} <claim> NX PX <ttl>`. If the claim
   fails, drop the ID. The current holder re-signals on release.
3. `LPOP out:{charger}`. If the LIST is empty, release the claim and stop.
4. Overwrite the claim with `messageId|connectionId` and dispatch the serialized
   CALL outside any Redis operation.

**Release** (on matching reply, timeout, or disconnect cleanup):

1. Compare-and-clear `active:out:{charger}`.
2. If `LLEN out:{charger} > 0`, `RPUSH out:ready <charger>`.

No wake-up is lost: every queued CALL either had a ready push after its
`RPUSH`, or a later release observes it. Blocked chargers never appear in a
scanned path. Other chargers are selected independently.

For example, while charger A awaits the reply to `A1`, `out:A` holds `[A2, A3]`
and `out:B` holds `[B1]`. A worker popping `A` from `out:ready` fails the claim
and drops it; a worker popping `B` dispatches `B1`. When `A1`'s reply arrives,
release pushes `A`, and `A2` is dispatched before `A3`.

### Compare-and-clear

Clearing an active key is an `ITransaction` with `Condition.StringEqual` on the
expected `messageId|connectionId`, followed by `KeyDelete`. A late completion,
or one from an old connection, cannot clear newer work.

## Worker execution

Keep a simple `Task.Run()` dispatch for now. Do not add bounded concurrency or a
new scheduling abstraction in this refactor.

Waiting for a charger reply occupies an active key, not a running task.
One consumer loop per Core process blocks on both the ingress LIST and
`out:ready` with a single `BLPOP`, then hands the item to `Task.Run()` according
to which key it came from. `BLPOP` serves keys in the order given, so a busy
ingress LIST would starve `out:ready`; alternate the key order on each call.
Do not busy-spin.

No cron job is required for normal processing. A periodic timeout check is a
separate concern for active CALLs that never complete. The active-key TTL is only
a backstop for crashed workers and lost replies.

## Trade-offs and open decisions

- **Duplicate inbound CALLs:** a charger retry with the same message ID while the
  first attempt is executing gets a CALLERROR. Retries usually happen only after a
  timeout. Decide whether that is acceptable, given the charger will treat the
  call as failed while the first execution may still succeed.
- **Ordering:** each outbound LIST preserves submission order per charger. Core
  hands each ingress frame to `Task.Run`, so a CALLRESULT and the charger's next
  CALL can be handled out of order. Strict socket-arrival ordering is not
  established by this design.
- **Worker crashes:** `LPOP` removes a CALL before it is dispatched, so a crash can
  lose it (at-most-once). `LMOVE` to a per-worker processing LIST would fix this
  without Lua; decide whether recovery is required before adding it. An active key
  left by a crash expires through its TTL.
- **TTL length:** the active-key TTL must exceed the longest legitimate handler or
  reply wait, or a still-running CALL loses its slot.
- **Timeouts:** define deadlines and how to settle a stuck CALL and release its
  active key. A timeout does not stop a handler already executing.
  Replaying uncertain work is not automatically safe.
- **Reconnects:** connection identity must prevent an old disconnect, reply, or
  cleanup from affecting a replacement socket. Decide whether a charger's waiting
  outbound CALLs are discarded or retained on reconnect.
- **Publication failures:** define settlement when delivery is uncertain. Do not
  clear an inbound active key as though its response was successfully handed off
  when that handoff is unknown.

## Milestones

### M1 — Agree on the minimal contract and queue behavior

Keep `OcppFrame`, `ClientDisconnect`, and connection identity. No promoted flag or
new family of sequencing DTOs. Confirm selection behavior and the open decisions
above. Retain legacy enum numbers until coordinated cutover.

**Exit:** the envelope and queue design are approved.

### M2 — Implement Redis selection and active-key operations

Add the per-charger outbound LISTs, the ready LIST, the `SET NX PX` claim, and the
compare-and-clear transaction, using only the existing multiplexers. Keep operations and their interface small and driven by actual router
usage.

**Exit:** competing replicas cannot activate different same-direction CALLs for
one charger simultaneously. A blocked charger does not prevent another charger
from being selected. No wake-up is lost under concurrent enqueue and release.
No Redis connections are added.

### M3 — Move sequencing and routing into Core

Route ingress frames and gRPC submissions through `OcppCallRouter`. Reuse current
action/command handlers and parser/writer. Move response serialization and
destination selection out of the host adapters. Retain command correlation and
execution outcomes.

**Exit:** both CALL directions and their replies follow the new queue behavior.

### M4 — Simplify WebApi and connect worker consumers

Remove WebApi's in-memory queues, active IDs, header parsing, and vacuum tasks.
Retain socket lifecycle, fragment assembly, route registration, and ordered
writes. Wire the single multi-key consumer loop with simple `Task.Run()`
dispatch.

**Exit:** WebApi relays opaque frames; Core owns OCPP decisions.

### M5 — Handle timeouts and disconnect cleanup

Implement only the timeout and reconnect policies agreed during review. Protect
new-session state from old-session events and settle outbound execution outcomes.

**Exit:** stuck active keys and disconnects are handled without clearing another
CALL's state.

### M6 — Verify and cut over

Verify same-direction sequencing, independent crossed CALLs, blocked-charger
skipping, duplicate inbound CALL rejection, reply matching, lost-wake-up
races, and cleanup across replicas. Run affected test projects and update
operational documentation.

Drain old traffic and reconnect sessions for the protocol/ownership cutover;
do not run incompatible old and new queue owners on the same traffic.

**Exit:** verified behavior, documented limitations, and coordinated rollout.

## Implementation workflow

Use a new DeepSeek V4.1 Flash agent for each milestone, sequentially. Review its
diff and verification independently. If fixes are needed, give a fresh agent
specific findings and acceptance criteria, then review those fixes.

Stop for the user's review after each milestone. Do not start the next milestone
without approval.

The plan ships as a whole; milestones are review checkpoints, not releases.
