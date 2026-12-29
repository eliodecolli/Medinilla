---
name: webhook-event-generator
description: Add or change a Medinilla webhook event end-to-end. Use when adding a new `EventType`, protobuf payload, completion snapshot, pure mapper, service-owned emission point, or when changing the data carried by existing webhook events, including payload timestamps. Covers producer ownership, payload resource timestamps versus the envelope timestamp, account scoping, N+1 avoidance, failure isolation, tests, and consumer documentation.
---

# Webhook Event Generator

Use this skill when adding a new outbound webhook event or changing an existing event's
payload or producer.

The webhook system publishes **completed application milestones** from Core to a Redis
Stream, which the Webhooks host fans out to configured HTTP endpoints. An event
is not a copy of an OCPP message and is not emitted from the transport layer.

## 1. Current architecture

```text
OCPP action (protocol adapter)
    -> owning application service processing entry point
        -> validate / resolve state / persist / commit
        -> capture envelope completion time, resource timestamp, and materialized snapshot
        -> pure mapper
        -> IApplicationEventEmitter
            -> MedinillaHttpEvent protobuf wrapper
            -> IChargerEventPublisher
            -> Redis stream
            -> Webhooks host -> HTTP subscribers
```

Ownership rules:

- The **application service** owns event selection and emission. It knows whether the
  operation actually completed.
- Actions only deserialize OCPP requests, await one service call, and translate the
  outcome into `CALL_RESULT` / `CALL_ERROR`.
- `OcppCallRouter` is dispatch/routing only. Do not add an event switch, mapper, or
  publication hook there.
- `IApplicationEventEmitter` owns wrapping, event ID generation, bounded publication,
  logging/metrics, and mapping/publication failure isolation. It must remain unaware of
  OCPP action names and database state.
- Exactly one service owns each event. Never emit the same completion from both an action
  and its service.

Current producers:

| Event type | Payload | Owner | Payload timestamp source |
|---|---|---|---|
| `charger.bootup` | `BootupEvent` | `ChargingStationBooting` | Persisted `ChargingStation.ModifiedAt` after boot |
| `connector.status` | `StatusNotificationEvent` | `StatusNotificationService` | OCPP-reported status time, else Medinilla receipt time |
| `transaction.started` / `transaction.ended` | `TransactionLifecycleEvent` | `TransactionService` | OCPP `TransactionEventRequest.timestamp` |
| `charger.registration.completed` | `ChargerRegistrationCompletedEvent` | `ChargerConfigService` | Operation-completion time; OCPP defines none |

Do not add a new event for something the existing events already represent. Extend the
existing payload only when the new data belongs to the same milestone.

## 2. Decide the event before writing code

Answer these before editing files:

1. **What completed application operation does this represent?**
   An event is a milestone, not an OCPP message receipt and not an intermediate state.
2. **Which service owns that operation?**
   If no service owns it, extract or create the service processing entry point first.
3. **What is the successful commit boundary?**
   Emit after the state change has committed, never before.
4. **What is the stable `EventType` string?**
   Use lowercase, dot-separated names such as `charger.bootup` or
   `transaction.ended`. It is a consumer-facing contract.
5. **What is the payload?**
   Include only fields consumers need. Include required identity fields
   (`charger_id`, `account_id`), the resource-change timestamp, and operation-specific
   values.
6. **What timestamp describes the resource change?**
   Every payload carries a `google.protobuf.Timestamp timestamp` for the change it
   describes. It is not the wrapper's `event_timestamp`. Check the OCPP 2.0.1
   specification for the relevant message and use case before deciding: OCPP may define
   the timestamp to use. If it does not, choose the appropriate business timestamp:
   a resource-specific change time or the operation-completion time. See section 4.
7. **What must not emit?**
   Failures, rejected operations, duplicates/replays, intermediate updates, and operations
   that did not persist.

## 3. File map

Use `<Name>` as the PascalCase payload name (`BootupEvent`, `FaultEvent`, etc.) and
`<event_type>` as the stable discriminator.

| Step | File |
|---|---|
| 1. Protobuf payload | `src/Core/Medinilla.Core.Abstractions/Protos/events/<Name>.proto` |
| 2. Protobuf registration | None — `src/Core/Medinilla.Core.Abstractions/Medinilla.Core.Abstractions.csproj` globs `Protos\events\*.proto` |
| 3. Event type constant | `src/Core/Medinilla.Core.Abstractions/Events/WebhookEventTypes.cs` |
| 4. Materialized snapshot | `src/Core/Medinilla.Core/Events/CompletionSnapshots.cs` |
| 5. Pure mapper | `src/Core/Medinilla.Core/Events/EventMappers.cs` |
| 6. Mapper registration | `src/Core/Medinilla.Core/ServiceExtensions.cs` |
| 7. Emission | The owning service under `src/Core/Medinilla.Core/Services/` (kernel) or `src/Core/Medinilla.Core.Ocpp201/v1/Services/` (module) |
| 8. Tests | `src/Tests/Medinilla.Core.Tests/` (kernel) or `src/Tests/Medinilla.Core.Ocpp201.Tests/` (module) |
| 9. Consumer docs | `src/Services/Medinilla.Webhooks.Service/README.md` |

Do not put event contracts in `Medinilla.Core.Ocpp201.DataTypes`. The event protobufs and the
`MedinillaHttpEvent` wrapper belong to `Medinilla.Core.Abstractions`.

## 4. Protobuf contract

Create `events/<Name>.proto`:

```proto
syntax = "proto3";

import "google/protobuf/timestamp.proto";

option csharp_namespace = "Medinilla.Core.Abstractions.Events";

message <Name> {
  string charger_id = 1;
  string account_id = 2;
  google.protobuf.Timestamp timestamp = 3;
  // Event-specific fields. Use the next unused field numbers.
}
```

Every event payload MUST carry exactly one `google.protobuf.Timestamp timestamp` field
describing the resource change. Map it with `Timestamp.FromDateTime(utcValue)`.

The payload timestamp is **not** `MedinillaHttpEvent.event_timestamp`. The envelope keeps
its existing processing-completion meaning; consumers order resource updates by the
payload timestamp, not by the envelope. Do not derive one from the other.

Before choosing the payload timestamp source, consult the OCPP 2.0.1 specification for
the relevant request, response, and use case. OCPP may already define the timestamp you
should use; do not replace an OCPP-defined time with a locally generated one. If OCPP
defines no timestamp for the milestone, choose the most meaningful business timestamp
available.

| Change represented | Timestamp source |
|---|---|
| Persisted resource state | The resource-specific timestamp that represents the change, when the model defines one (e.g. `ChargingStation.ModifiedAt` for boot, `EvseConnector.ModifiedAt` for connector status); otherwise the operation-completion time or another explicit domain timestamp |
| OCPP event that defines a time | The OCPP-reported timestamp, normalized to UTC; use receipt time only when the charger omitted it |
| Milestone with no OCPP-defined timestamp | The time the business operation completed, captured by the owning service |

If a payload already has a timestamp field with this meaning, rename it to `timestamp` and
keep its field number. Do not add a second timestamp to the same payload.

Contract rules:

- `charger_id` is the Medinilla client identifier, not a manufacturer serial number.
- `account_id` is the owning account UUID in canonical `D` format.
- Use `optional` when absence is meaningful.
- Use `int32` for OCPP EVSE/connector identifiers.
- Use `string` for UUIDs in wire contracts.
- Do not expose secrets, credentials, tracked entities, or unfiltered database dumps.
- Do not mirror an OCPP DTO wholesale. Select the processed values consumers need.
- Use the next unused field number. Do not renumber existing fields. If a field was
  removed from a published contract, reserve its number and name instead of reusing them.
- The `Medinilla.Core.Abstractions` project already globs this folder; no per-file registration is needed:

```xml
<Protobuf Include="Protos\events\*.proto" GrpcServices="None" ProtoRoot="Protos" />
```

## 5. Event type constant

Add the discriminator in `WebhookEventTypes.cs`:

```csharp
/// <summary>Payload: <see cref="<Name>"/>.</summary>
public const string <ConstantName> = "<event_type>";
```

Keep the XML doc comment. Consumers select the payload parser from this value.

## 6. Materialized snapshot

Add a plain record to `CompletionSnapshots.cs`. The snapshot must be fully materialized
before mapping and must not contain EF entities, navigation properties, or deferred
queries.

```csharp
public sealed record <Name>Snapshot(
    string ChargerId,
    Guid AccountId,
    DateTime TimestampUtc,
    // Event-specific materialized values.
);
```

Use primitives, enums, and simple immutable collections. `TimestampUtc` is the payload's
resource-change timestamp, materialized by the owning service. If a value is optional and
not already available from processing, omit it rather than adding an enrichment query.

## 7. Pure mapper

Add a mapper class to `EventMappers.cs`, following the existing style:

```csharp
public sealed class <Name>EventMapper
{
    public <Name> Map(<Name>Snapshot snapshot)
    {
        return new <Name>
        {
            ChargerId = snapshot.ChargerId,
            AccountId = snapshot.AccountId.ToString("D"),
            Timestamp = Timestamp.FromDateTime(snapshot.TimestampUtc),
            // Copy event-specific values.
        };
    }
}
```

Mapper rules:

- Synchronous method, no `Task`.
- No `DbContext`, repository, unit of work, HTTP client, Redis, logger, or service
  dependency.
- No clock reads. All timestamps come from the snapshot.
- Do not choose the timestamp source in the mapper. The service materializes the correct
  resource-change instant and the mapper only converts it to protobuf.
- No database queries, lazy loading, or `IQueryable` enumeration.
- No tracked entities. The caller passes primitives/snapshots only.
- Preserve optional-field absence with protobuf presence; do not fabricate values.
- Map repeated values with a deterministic order when order is consumer-visible.

Register a kernel mapper in `AddMedinillaCore` (`src/Core/Medinilla.Core/ServiceExtensions.cs`):

```csharp
services.AddScoped<<Name>EventMapper>();
```

`IApplicationEventEmitter` is already registered there. A mapper owned by a protocol module is registered
in that module's extension method (for OCPP 2.0.1, `AddOcpp201()`).

## 8. Service-owned emission

Emit from the owning service at the successful completion point.

```csharp
await context.SaveChangesAsync();

// Payload timestamp: choose the source from section 4.
var resourceTimestampUtc = chargingStation.ModifiedAt!.Value; // example: persisted resource

var snapshot = new <Name>Snapshot(
    clientIdentifier,
    chargingStation.AccountId,
    resourceTimestampUtc,
    // Values already used by the operation.
);

// Envelope timestamp: processing-completion time, independent of the payload timestamp.
var completedAtUtc = DateTimeOffset.UtcNow;
await eventEmitter.TryEmitAsync(
    WebhookEventTypes.<ConstantName>,
    completedAtUtc,
    () => eventMapper.Map(snapshot));
```

Rules:

- Emit **after** the operation's commit.
- Capture `completedAtUtc` immediately after the commit, not after optional queries. It is
  for the `MedinillaHttpEvent` wrapper only.
- Materialize the payload's resource timestamp from its defined source. Do not substitute
  `completedAtUtc` when a persisted or OCPP-reported timestamp exists.
- For a persisted resource, read its timestamp after the commit rather than inventing one
  with a second clock read.
- Keep mapper invocation inside the synchronous payload factory.
- Await publication. Do not use `Task.Run`, fire-and-forget, or request-scoped work after
  the scope ends.
- Do not add try/catch that changes the operation outcome. The emitter isolates mapping
  and transport failures, so a webhook failure must not reject a committed operation.
- Do not return `RpcResult` from the service or pass `OcppCallRequest` into it.
- Do not emit for failures, rejected operations, duplicates, replayed sequence numbers,
  or intermediate updates unless the event contract explicitly represents them.
- Emit one event per completed milestone. Do not create a generic "something happened"
  event with an action-name switch.

### Account scoping without N+1

Every event that concerns a charger must carry `account_id`.

Get it from the `ChargingStation` already loaded by the operation:

```csharp
var chargingStation = await context.GetChargingStation(clientIdentifier);
var accountId = chargingStation.AccountId;
```

Do **not**:

- Query `Account` separately per event.
- Add an account lookup just to fill the payload.
- Put an account lookup in the mapper.
- Iterate chargers/connectors and query the account for each row.

If the operation creates a new charger, use the account ID assigned during that same
operation. If the account ID is genuinely unavailable without another read, stop and
reassess the operation boundary rather than hiding an N+1 in event code.

### Optional fields and snapshot queries

Prefer values already produced by processing. Never add a per-event enrichment query just
to populate an optional field. If a snapshot query is genuinely required:

- It belongs explicitly to the owning service.
- Keep it bounded and cancellation-aware.
- Do not start it before the completion timestamp if it is not part of the operation.
- Do not abandon a running query while disposing or reusing its `DbContext`.
- Do not move the query into the mapper or emitter.

Do not replace a complete multi-row snapshot with only the last processed chunk merely to
avoid a query.

## 9. Tests

Read the `tests` skill and assess each candidate before writing test code.

Recommended minimum coverage:

| Scenario | Why | Decision |
|---|---|---|
| Mapper transforms the snapshot, including `account_id`, payload timestamp, and optional presence | Protects the consumer contract | Include |
| Payload timestamp matches its defined source | Protects consumer ordering semantics | Include |
| Owning service emits after a successful commit | Proves the operation boundary and ownership | Include |
| Failure/duplicate/intermediate path does not emit | Prevents false milestones | Include when the branch exists |
| Event mapping/transport failure leaves processing successful | Proves failure isolation | Reuse existing emitter coverage; add one service case if this producer is the first |
| Every DTO field setter or entity property | No application behavior | Skip |
| EF metadata / table/column mapping | Prohibited model metadata test | Skip |

Use `FakeApplicationEventEmitter` for service emission tests:

```csharp
var emitted = Assert.Single(emitter.Events);
Assert.Equal(WebhookEventTypes.<ConstantName>, emitted.EventType);
var payload = Assert.IsType<<Name>>(emitted.Payload);
Assert.Equal(accountId.ToString("D"), payload.AccountId);
Assert.Equal(expectedResourceTimestampUtc, payload.Timestamp.ToDateTime());
```

For failure isolation, use a real `ApplicationEventEmitter` with a throwing
`IChargerEventPublisher` and assert the service operation still succeeds.

Do not add live Redis, real HTTP, or shared-database tests for a producer change.

## 10. Documentation

Update documentation that describes the current contract and producer inventory:

- `src/Services/Medinilla.Webhooks.Service/README.md` — add the event to the event table and document
  its payload fields and emission rule.
- the Webhooks host `README.md` under `src/Services/` — add the `EventType` to the payload mapping
  table and describe producer ownership, ordering, and optional-field semantics.
- Any current review/ownership document that enumerates events or producers, if one is
  explicitly current rather than historical.
- Do not rewrite historical review findings as if they were current validation. Add a
  clear current-status note instead.

Document:

- The stable `EventType` string.
- When exactly the event is emitted.
- Which service owns it.
- Required identity fields (`charger_id`, `account_id`).
- The payload timestamp source and that it is distinct from the envelope's
  `event_timestamp`.
- Optional-field absence semantics.
- Any ordering or replay limitations.
- Any unresolved payload-scope question. Do not silently present accumulated or partial
  data as authoritative.

## 11. Verification

From the repository root:

```bash
dotnet test src/Tests/Medinilla.Core.Tests/Medinilla.Core.Tests.csproj --no-restore --verbosity minimal
dotnet test src/Tests/Medinilla.Core.Ocpp201.Tests/Medinilla.Core.Ocpp201.Tests.csproj --no-restore --verbosity minimal
dotnet test src/Tests/Medinilla.Services.Tests/Medinilla.Services.Tests.csproj --no-restore --verbosity minimal
dotnet test src/Tests/Medinilla.Transport.Webhooks.Tests/Medinilla.Transport.Webhooks.Tests.csproj --no-restore --verbosity minimal
git diff --check
```

No live database, migrations, Redis, deployment, or real HTTP validation is required for
an event producer change. Do not run application startup or seed scripts as a shortcut.

## 12. Checklist

```
[ ] Event represents a completed application milestone
[ ] Exactly one owning service selected
[ ] Payload proto added under `src/Core/Medinilla.Core.Abstractions/Protos/events` (globbed by the csproj)
[ ] EventType constant added to WebhookEventTypes
[ ] Snapshot contains only materialized values, account_id, and the payload timestamp
[ ] Timestamp source checked against the OCPP 2.0.1 specification for the relevant message/use case
[ ] Payload has exactly one resource-change timestamp sourced from persisted data, the OCPP event, or operation completion
[ ] Mapper is synchronous, pure, and has no I/O or clock reads
[ ] Mapper registered in AddMedinillaCore (or the owning module's extension)
[ ] Service supplies the payload timestamp and emits after commit
[ ] Envelope DateTimeOffset.UtcNow is captured after commit and kept separate from the payload timestamp
[ ] account_id comes from the already-loaded ChargingStation (no N+1)
[ ] No emission on failure, duplicate, replay, or intermediate state
[ ] action/router emit nothing
[ ] Tests cover mapper contract, successful emission, and no-emission branch
[ ] Plan, README, and current event inventory updated
[ ] Focused tests pass and git diff --check is clean
```

## 13. Common mistakes

- Publishing from `OcppCallRouter` or an action.
- Adding a second emitter for the same completion.
- Capturing the envelope timestamp before commit or after an optional query.
- Using the envelope's `event_timestamp`/`completedAtUtc` as the payload's resource
  timestamp.
- Adding a second timestamp to a payload instead of renaming an existing field that
  already describes the resource change.
- Using receipt or business-completion time when a persisted resource timestamp or an
  OCPP-reported event timestamp exists.
- Assuming every persisted resource has a `ModifiedAt` field, or choosing a timestamp
  without checking what the OCPP specification defines for the message/use case.
- Adding a per-event `Account` lookup, or querying account inside a mapper.
- Passing a tracked `ChargingStation` into a mapper.
- Putting an event proto outside `Protos/events` (the csproj globs only `Protos\events\*.proto`).
- Forgetting the `WebhookEventTypes` constant or README mapping.
- Emitting on an OCPP `Updated` event or a duplicate sequence number.
- Making the mapper async or letting it read the clock.
- Letting a publication failure turn committed processing into an OCPP error.
- Documenting accumulated or incomplete data as an authoritative complete snapshot.
