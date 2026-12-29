---
name: commands-generator
description: Scaffold a new OCPP 2.0.1 charger command end-to-end (command, OCPP DTOs, gRPC contract, gRPC service method, gRPC->OCPP mapping).
---

## What this skill produces
Everything needed to add a new outbound OCPP action (CSMS -> charger):

1. A per-action gRPC API proto and the `rpc` declaration in the OCPP service in `Medinilla.Adapters.Grpc.Contracts`.
2. The gRPC service method implementation in `src/Core/Medinilla.Adapters.Grpc/Services/MedinillaGrpc.cs`.
3. The `gRPC -> OCPP payload` mapping as a partial `MedinillaMapping` class in `src/Core/Medinilla.Adapters.Grpc/Mapping/ocpp/<CommandName>Mapping.cs`.
4. The OCPP payload `Request`/`Response` DTOs in `src/Core/Medinilla.Core.Ocpp201/DataTypes/Contracts/` (plus any common types under `Contracts/Common/`).
5. The command class in `src/Core/Medinilla.Core.Ocpp201/Commands/Ocpp201/` (response handlers only — no mapping, no call-building).
6. Keyed registration in `AddOcppChargerCommands` under `OcppProtocols.Ocpp201` and the action constant in `OcppActionNames`.

The skill does **not** implement the rich `HandleResponse` logic — it is left as a minimal stub for the developer to fill in. The handler parses the response and returns an `ExecutionOutcome`; the router writes the audit row from that outcome. The command does **no mapping**: a single `OcppCallRequest` is built in the gRPC service method and handed to the router.

## CSMS -> charger audit (mandatory)

Every outbound OCPP call (CSMS -> charger) is audited end-to-end via `ICommandExecutionService`, but commands never touch that service themselves:

- When the gRPC method submits the call to the router and the router successfully dispatches it, the router calls `executionService.RegisterExecution(clientIdentifier, messageId, action)` (see `src/Core/Medinilla.Core/Routing/OcppCallRouter.cs`). This writes a `CommandExecution` row (`Completed = false`, `Error = false`) so callers can later correlate the audit by message id.
- When the charger replies with a CALLRESULT, the router invokes the matching `IOcppChargerCommand.HandleResponse`. The command returns an `ExecutionOutcome` (`src/Core/Medinilla.Core/Services/ExecutionOutcome.cs`) with `Failed` and `Info`, and the router closes the row from it by calling `executionService.SetExecutionResult(...)` with `new ExecutionResult(messageId, action, outcome.Failed, outcome.Info)` (`Completed = true`, `Error = Failed`, `EndTime = UtcNow`).
- Every CALLERROR reply is handled by the router, not by the command: the router logs it and writes a failed row with `ErrorDescription`.
- If the action has no registered command or `HandleResponse` throws, the router logs it and writes a failed row.

`ExecutionResult` (`src/Core/Medinilla.Core/Services/ExecutionResult.cs`) is `record ExecutionResult(string MessageId, string ActionName, bool Error, string? ErrorMessage)`. The router builds it with the action from the routing table (the command's own `Action` property, e.g. `OcppActionNames.<NewAction>`).

Because the router closes the row from the outcome, a command cannot leave a row open. Write the command to compute the right `Failed` and `Info` values (see [Step 5](#step-5--command-skeleton)).

Do not explore other already-implemented commands unless you are told the scaffold is wrong. Follow the directions in this skill end-to-end.

## What goes where
Use `<NewAction>` as the placeholder for the new OCPP action's PascalCase name (e.g. `GetVariables`, `Reset`, `UnlockConnector`). The same name is reused in every file below.

| Step | File |
| --- | --- |
| 1. gRPC request/response API | `src/Core/Medinilla.Adapters.Grpc.Contracts/Service/ocpp/<NewAction>API.proto` |
| 1. gRPC `rpc` and API import | `src/Core/Medinilla.Adapters.Grpc.Contracts/Service/ocpp/OcppService.proto` |
| 1. (optional) shared OCPP sub-message | `src/Core/Medinilla.Adapters.Grpc.Contracts/Contracts/ocpp/<Name>.proto` |
| 1. proto registration | `src/Core/Medinilla.Adapters.Grpc.Contracts/Medinilla.Adapters.Grpc.Contracts.csproj` (every new proto must be explicit) |
| 2. Service method | `src/Core/Medinilla.Adapters.Grpc/Services/MedinillaGrpc.cs` |
| 3. Mapping | `src/Core/Medinilla.Adapters.Grpc/Mapping/ocpp/<NewAction>Mapping.cs` |
| 4. OCPP payload DTOs | `src/Core/Medinilla.Core.Ocpp201/DataTypes/Contracts/<NewAction>Request.cs`, `.../<NewAction>Response.cs` |
| 4. (optional) common type | `src/Core/Medinilla.Core.Ocpp201/DataTypes/Contracts/Common/<Name>.cs` |
| 5. Command class | `src/Core/Medinilla.Core.Ocpp201/Commands/Ocpp201/<NewAction>Command.cs` |
| 6a. Action constant | `src/Core/Medinilla.Core.Abstractions/WAMP/OcppActionNames.cs` |
| 6b. DI registration | `src/Core/Medinilla.Core.Ocpp201/ServiceExtensions.cs` (`AddOcppChargerCommands`) |

## Interface
`IOcppChargerCommand` (`src/Core/Medinilla.Core/Routing/IOcppChargerCommand.cs`, namespace `Medinilla.Core.Routing`):

```csharp
public interface IOcppChargerCommand
{
    string Action { get; }
    Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result);
}
```

`ExecutionOutcome` (`src/Core/Medinilla.Core/Services/ExecutionOutcome.cs`) is `sealed record ExecutionOutcome(bool Failed, string? Info)` and exposes `ExecutionOutcome.Unreadable` (`true`, `"Incoming charger response could not be serialized."`). Both the interface and the outcome type live in the kernel; commands are keyed by protocol name (`OcppProtocols.Ocpp201` for this module).

There is **no `BuildCall`**, **no `HandleError`**, and **no payload mapping** on the command. Commands are thin: they parse the response and return an `ExecutionOutcome`; the router writes the audit row from it (see [CSMS -> charger audit](#csms---charger-audit-mandatory)). If a command ever needs another service, inject it through the constructor.

## Architecture (outbound flow)
`gRPC caller -> MedinillaGrpc.<NewAction>(request) -> MedinillaMapping.Map<NewAction>(request) -> OcppCallRequest -> IOcppCallRouter.SubmitCallAsync -> RoutingTable (msgId -> action) -> Charger -> ... -> IOcppCallRouter.HandleFrameAsync -> HandleOutboundReplyAsync -> RoutingTable lookup -> IOcppChargerCommand.HandleResponse (CALLERROR handled by the router)`

- The gRPC service method generates a fresh `MessageId`, calls the mapping, serializes the payload (camelCase, enums-as-strings, omit nulls), builds an `OcppCallRequest(messageId, OcppActionNames.<NewAction>, payloadJson)`, and calls `IOcppCallRouter.SubmitCallAsync(clientIdentifier, ocppRequest)`.
- `OcppCallRouter.HandleFrameAsync` (`src/Core/Medinilla.Core/Routing/OcppCallRouter.cs`) parses each inbound frame and routes CALLRESULT / CALLERROR replies to `HandleOutboundReplyAsync`.
- `OcppCallRouter.HandleOutboundReplyAsync` looks up the inbound `MessageId` in the routing table, finds the `Action`, removes the entry, and asks `IOcppChargerCommandFactory.GetCommand(action)` for the matching `IOcppChargerCommand`. For a CALLRESULT it invokes `HandleResponse` and closes the audit row from the returned `ExecutionOutcome`. For a CALLERROR it skips the command, logs the error, and writes a failed audit row with `ErrorDescription`. A missing command or a handler that throws also yields a failed row.
- `OcppChargerCommandsFactory` (`src/Core/Medinilla.Core/Routing/OcppChargerCommandsFactory.cs`) is resolved with the protocol's keyed `IEnumerable<IOcppChargerCommand>` (`[FromKeyedServices]`) and keys its registry by the command's `Action` string — each `Action` has exactly one command per protocol.

---

## Step 1 — gRPC contract

The gRPC project is split by service. Outbound charger commands belong to the **OCPP** tree (`Service/ocpp`, `Contracts/ocpp`) and the existing `OcppService`; do not add them to `Service/query`, `Contracts/query`, or `QueryService`.

There is no shared shared-types proto anymore. Each operation owns a `<NewAction>API.proto` containing its request and response messages. `Error` remains shared in `Service/ocpp/Error.proto`.

### 1a. Create `<NewAction>API.proto`
Create `src/Core/Medinilla.Adapters.Grpc.Contracts/Service/ocpp/<NewAction>API.proto`:

```proto
syntax = "proto3";

option csharp_namespace = "Medinilla.Adapters.Grpc.Contracts.Service";

import "Service/ocpp/Error.proto";

package medinilla.core.grpc;

message <NewAction>Request {
    string client_identifier = 1;
    // action-specific gRPC fields go here
}

message <NewAction>Response {
    Error error = 1;
}
```

If the API needs a reusable OCPP-facing sub-message, put it in `src/Core/Medinilla.Adapters.Grpc.Contracts/Contracts/ocpp/<Name>.proto`. Give it `csharp_namespace = "Medinilla.Adapters.Grpc.Contracts"` and `package medinilla.core.grpc`, then import it from the API file with its repository-root-relative path:

```proto
import "Contracts/ocpp/<Name>.proto";
```

Do not duplicate `Error`; always import `Service/ocpp/Error.proto`.

### 1b. Register every new proto in `Medinilla.Adapters.Grpc.Contracts.csproj`
`src/Core/Medinilla.Adapters.Grpc.Contracts/Medinilla.Adapters.Grpc.Contracts.csproj` does **not** glob proto files. Add the action API explicitly to its existing protobuf item group:

```xml
<Protobuf Include="Service\ocpp\<NewAction>API.proto" />
```

If a contract proto was created, register that too:

```xml
<Protobuf Include="Contracts\ocpp\<Name>.proto" />
```

### 1c. Import the API and declare the RPC in `OcppService.proto`
Update `src/Core/Medinilla.Adapters.Grpc.Contracts/Service/ocpp/OcppService.proto`. Add the API import alongside the existing OCPP API imports:

```proto
import "Service/ocpp/<NewAction>API.proto";
```

Then add the RPC to the existing service block:

```proto
service OcppService {
    rpc <NewAction> (<NewAction>Request) returns (<NewAction>Response) {}
}
```

Keep `option csharp_namespace = "Medinilla.Adapters.Grpc.Contracts.Service"` and `package medinilla.core.grpc`; these intentionally match the other OCPP API files.

---

## Step 2 — gRPC service method
Add the override to `src/Core/Medinilla.Adapters.Grpc/Services/MedinillaGrpc.cs` (alongside the other `OcppServiceBase` overrides). The method:

- Logs the request with `an` / `mi` / `ci` (action / messageId / clientIdentifier).
- Generates a fresh `messageId`.
- Calls `MedinillaMapping.Map<NewAction>(request)`.
- Serializes via `OcppPayloadSerializer.SerializePayload(payload)` (it already sets camelCase + enum-as-string + omit-null).
- Builds an `OcppCallRequest(messageId, OcppActionNames.<NewAction>, payloadJson)` and hands it to the private `SubmitAsync` helper (see below).
- Catches `ChargerNotConnectedException` separately — that's the only way to surface "charger is offline" as a real OCPP `CALLERROR` to the caller; the generic `catch (Exception)` is the fallback.

```csharp
public override async Task<<NewAction>Response> <NewAction>(<NewAction>Request request, ServerCallContext context)
{
    try
    {
        var messageId = Guid.NewGuid().ToString();
        log.LogInformation("Request: {an} msgId={mi} ci={ci}",
            OcppActionNames.<NewAction>,
            messageId,
            request.ClientIdentifier);

        var payload = MedinillaMapping.Map<NewAction>(request);

        var ocppRequest = new OcppCallRequest(messageId, OcppActionNames.<NewAction>, OcppPayloadSerializer.SerializePayload(payload));
        await SubmitAsync(request.ClientIdentifier, ocppRequest);
        return new <NewAction>Response()
        {
            Error = new Error() { HasError = false },
        };
    }
    catch (ChargerNotConnectedException e)
    {
        return new <NewAction>Response()
        {
            Error = NotConnectedError(e, OcppActionNames.<NewAction>)
        };
    }
    catch (Exception e)
    {
        log.LogError("{ci}: {an}: Error: {msg}", request.ClientIdentifier, OcppActionNames.<NewAction>, e.Message);
        return new <NewAction>Response()
        {
            Error = new Error() { HasError = true, Message = e.Message },
        };
    }
}
```

**`SubmitAsync` helper** — already defined at the bottom of `MedinillaGrpc` from a previous refactor. It owns the scope/router lifetime so the per-method body stays focused on building the OCPP call. The helper **must be `async`/`await`** (not return the Task directly) — otherwise `using var scope` would dispose before the router's own awaits resolve.

```csharp
private async Task SubmitAsync(string clientIdentifier, OcppCallRequest request)
{
    using var scope = serviceProvider.CreateScope();
    var router = scope.ServiceProvider.GetRequiredKeyedService<IOcppCallRouter>(OcppProtocols.Ocpp201);
    await router.SubmitCallAsync(clientIdentifier, request);
}
```

The required usings already in the file: `Grpc.Core`, `Medinilla.Adapters.Grpc.Contracts` (only if the request uses shared sub-messages), `Medinilla.Adapters.Grpc.Contracts.Service`, `Medinilla.Core.Services`, `Medinilla.Core.Exceptions`, `Medinilla.Core.DataAccess.Exceptions`, `Medinilla.Adapters.Grpc.Mapping`, `Medinilla.Core.Abstractions`, `Medinilla.Core.Abstractions.WAMP`, `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.Logging`, `System.Text` (for `Encoding.UTF8`). Don't add duplicates — `System.Text.Json` and `System.Text.Json.Serialization` are **not** needed because the helper uses `OcppPayloadSerializer`.

---

## Step 3 — Mapping (gRPC -> OCPP payload)
Create `src/Core/Medinilla.Adapters.Grpc/Mapping/ocpp/<NewAction>Mapping.cs`. OCPP mappings live under `Mapping/ocpp`; `Mapping/query` is reserved for the separate query service. One static method per command, named `Map<NewAction>`:

```csharp
using Medinilla.Core.Ocpp201.DataTypes.Contracts;

namespace Medinilla.Adapters.Grpc.Mapping;

public partial class MedinillaMapping
{
    public static <NewAction>Request Map<NewAction>(Medinilla.Adapters.Grpc.Contracts.Service.<NewAction>Request request)
    {
        return new <NewAction>Request
        {
            // map gRPC fields -> OCPP payload DTO fields here
        };
    }
}
```

Rules:

- Reuse existing common types under `src/Core/Medinilla.Core.Ocpp201/DataTypes/Contracts/Common/` (namespace `Medinilla.Core.Ocpp201.DataTypes.Contracts.Common`) — don't redefine them.
- Be tolerant of null collections (`?.Where(x => x is not null).Select(...).ToList() ?? []`).
- For enum strings, use `Enum.TryParse<TEnum>(s, out var v) ? v : null` (or a sensible default).

---

## Step 4 — OCPP payload DTOs
Wire payload for the OCPP message itself (what `OcppCallRequest.Payload` is serialized from/to). One file per DTO:

`src/Core/Medinilla.Core.Ocpp201/DataTypes/Contracts/<NewAction>Request.cs`:

```csharp
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class <NewAction>Request
{
    // OCPP-schema-shaped fields go here
}
```

`src/Core/Medinilla.Core.Ocpp201/DataTypes/Contracts/<NewAction>Response.cs`:

```csharp
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public class <NewAction>Response
{
    // OCPP-schema-shaped fields go here
}
```

**DTO generation rule — read the JSON schema, do not invent.** Populate the `Request` and `Response` property types from the action's OCPP JSON schema in `docs/OCPP-2.0.1_part3_JSON_schemas/OCPP-2.0.1_part3_JSON_schemas/<NewAction>Request.json` and `.../<NewAction>Response.json`. Read both files **before** writing any DTO — the schema is the source of truth for field names, types, optionality, enums, and references to common types. Reuse existing common types under `Contracts/Common/` wherever the schema's `$ref` points to them — don't redefine them. If the schema references a common type that doesn't exist yet, add it under `src/Core/Medinilla.Core.Ocpp201/DataTypes/Contracts/Common/`, again shaped by the schema.

---

## Step 5 — Command skeleton
`src/Core/Medinilla.Core.Ocpp201/Commands/Ocpp201/<NewAction>Command.cs`. The command parses the response and returns an `ExecutionOutcome`; the router writes the audit row from it. There is no `HandleError` — the router handles every CALLERROR. If the command ever needs another service, take it as a constructor parameter.

Status-based response skeleton:

```csharp
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Routing;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.Commands.Ocpp201;

internal sealed class <NewAction>Command(ILogger<<NewAction>Command> log) : IOcppChargerCommand
{
    public string Action => OcppActionNames.<NewAction>;

    public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
    {
        var response = result.As<<NewAction>Response>();
        if (response is null)
        {
            log.LogError("{mid} could not be deserialized.", result.MessageId);

            return Task.FromResult(ExecutionOutcome.Unreadable);
        }

        var failed = response.Status != <StatusEnum>.Accepted;
        var info = response.StatusInfo.Describe(response.Status);

        log.LogInformation("(<NewAction>) {mi}: status={status}", result.MessageId, info);

        return Task.FromResult(new ExecutionOutcome(failed, info));
    }
}
```

`StatusInfoExtensions.Describe(this StatusInfo? info, object status)` lives in `Medinilla.Core.Ocpp201.DataTypes.Contracts.Common` and returns `"{status}"` or `"{status} ({ReasonCode}: {AdditionalInfo})"`. If `HandleResponse` needs to await something, make it `async Task<ExecutionOutcome>` instead of wrapping with `Task.FromResult`.

Outcome rules:

- If deserialization fails: log the error as shown and return `ExecutionOutcome.Unreadable` (`Failed = true`, `Info = "Incoming charger response could not be serialized."`).
- If deserialization succeeds and every item/status is `Accepted`: `Failed = false`. For a single-status response, pass the formatted status from `response.StatusInfo.Describe(response.Status)` as `Info`; for list-based responses pass `null` unless there is a useful summary.
- If any item/status is not `Accepted` (charger refused, unknown component / variable, or any status outside the OCPP 2.0.1 spec for the action): `Failed = true`, and pass a human-readable summary of the failing items as `Info`. Mirror the pattern used by `SetVariablesCommand`/`GetVariablesCommand` — collect the failing items into a `StringBuilder` and pass `sb.Length > 0 ? sb.ToString() : null`. Even "unknown" statuses (`UnknownComponent`, `UnknownVariable`, or anything outside the spec) count as failures: from a CSMS perspective, asking the charger for something it doesn't know about is a real configuration / support problem worth surfacing. For a single-status response, use `response.StatusInfo.Describe(response.Status)` as `Info`.

CALLERROR is handled entirely by the router, so there is nothing to implement for it in the command.

---

## Step 6 — Registration

### 6a. Action constant — `src/Core/Medinilla.Core.Abstractions/WAMP/OcppActionNames.cs`

```csharp
public const string <NewAction> = "<NewAction>";
```

### 6b. DI — `src/Core/Medinilla.Core.Ocpp201/ServiceExtensions.cs`

```csharp
private static void AddOcppChargerCommands(IServiceCollection services)
{
    services.AddKeyedScoped<IOcppChargerCommand, <NewAction>Command>(OcppProtocols.Ocpp201);
    // ...existing registrations...
}
```

Do not add an unkeyed `IOcppChargerCommand` registration; each protocol's command factory only receives the
commands registered under its own key.