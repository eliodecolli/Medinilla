# OCPP 1.6 Coverage

**NOTE**: This document is AI-generated based on a cross-reference between the actual source code and the OCPP 1.6 specification. While it aims to be as precise as possible, the main purpose of this is to keep track of touched features.

---

Medinilla is a CSMS. **Actions** are messages received from the charger
(`src/Core/Medinilla.Core.Ocpp16/Actions/Ocpp16/`); **Commands** are messages sent to the
charger (`src/Core/Medinilla.Core.Ocpp16/Commands/Ocpp16/`). Both are keyed services under
`OcppProtocols.Ocpp16` (`"ocpp1.6"`); see [Architecture](documentation/architecture.md#kernel-and-modules) for
the kernel and module structure.

Payloads use camelCase field names and string enum values from the OCPP 1.6 JSON schemas.
The protocol profile defines `FormationViolation` and `OccurenceConstraintViolation` (the
OCPP 1.6 spelling); malformed CALLs with a readable message id are answered with
`FormationViolation`, and unknown message types are ignored without a reply. Chargers
negotiate `ocpp1.6` with the `Sec-WebSocket-Protocol` header on the shared
`/ws/{clientIdentifier}` endpoint; see [Gateway](documentation/gateway.md#subprotocol-choice)
and [Charger Authentication](documentation/charger-authentication.md). Until a charger's
`BootNotification` is accepted, the router answers every other registered action with
`SecurityError`; an unregistered action gets `NotImplemented`.

The OCPP 1.6 specification groups messages into six feature profiles. Core is mandatory;
the other five are optional. The catalogue below lists every message and direction, its
handler, and for commands the gRPC call that triggers it. Handler means the action class for
charger → CSMS messages and the command class for CSMS → charger replies; request builders
are `ChargerOperations` for `RemoteStartTransaction`, `RemoteStopTransaction` and `Reset`,
and `Ocpp16ConfigurationOperations` for the configuration, availability, unlock and clear
cache commands.

## Feature profiles

| Profile | Messages | Medinilla coverage |
|---|---|---|
| Core | 16 names (17 directions) | **Partial** — all actions and commands except CSMS → charger `DataTransfer` |
| Firmware Management | 4 | **None** |
| Local Auth List Management | 2 | **None** |
| Reservation | 2 | **None** |
| Smart Charging | 3 | **None** |
| Remote Trigger | 1 | **None** |

`DataTransfer` is one message name that the OCPP 1.6 specification allows in both directions;
it appears twice in the Core table below because only one direction is implemented.

### Core Profile

| Message | Sender | Status | Handler | Limits / gRPC call |
|---|---|---|---|---|
| Authorize | Charger | Implemented | `AuthorizeAction` | `idTag` matched case-insensitively; `expiryDate` returned when set. Credit, EVSE, location and time restrictions map to `Blocked`; `Unknown` maps to `Invalid`; authorization-setting read errors reply `Invalid`. |
| BootNotification | Charger | Implemented | `BootNotificationAction` | `status` is `Accepted` or `Rejected`, never `Pending`; response carries server time and a fixed 60 s `interval`. An accepted boot clears stored `rebootRequired` flags. Unknown chargers are rejected unless auto-registration names an existing account. |
| ChangeAvailability | CSMS | Implemented | `ChangeAvailabilityCommand` | `Ocpp16Service.ChangeAvailability`: `connector_id` ≥ 0 (0 = whole charge point); `type` must be `Operative` or `Inoperative`; `Accepted` and `Scheduled` succeed. |
| ChangeConfiguration | CSMS | Implemented | `ChangeConfigurationCommand` | `Ocpp16Service.ChangeConfiguration`; `Ocpp16Service.RotateAuthorizationKey` also sends it for `AuthorizationKey`. Key is non-blank and at most 50 characters and value is at most 500; `AuthorizationKey` is refused on this call; `Accepted` and `RebootRequired` succeed and store the value; CALLERROR text is hidden in the audit (error code only). |
| ClearCache | CSMS | Implemented | `ClearCacheCommand` | `Ocpp16Service.ClearCache`: no request fields and no CSMS-side state change; only `Accepted` succeeds. |
| DataTransfer | Charger → CSMS | Implemented | `DataTransferAction` | `vendorId` is required; always replies `UnknownVendorId` without `data`. |
| DataTransfer | CSMS → Charger | Missing | — | No CSMS → charger command, response handler or gRPC call is registered. |
| GetConfiguration | CSMS | Implemented | `GetConfigurationCommand` | `Ocpp16Service.GetConfiguration`: optional `key` list; each key is non-blank and at most 50 characters, and an empty or omitted list requests all keys. The reply updates stored configuration read by `Ocpp16Service.ListStoredConfiguration`, removes stored keys listed in `unknownKey`, and ignores `AuthorizationKey`. |
| Heartbeat | Charger | Implemented | `HeartbeatAction` | Returns server time; stores no state. |
| MeterValues | Charger | Implemented | `MeterValuesAction` | Positive `transactionId` links a known transaction (also after stop); absent, zero or unknown IDs store unlinked readings; `-1` links only when exactly one open, unconfirmed transaction that started by the message timestamp and is not marked `SupersededByNewStart` exists on that connector. Only `Raw` or omitted `format` is stored; account `AllowedMeasurands` filters readings when set (blank stores all); unknown `context` becomes `Other`, unknown `location` becomes `Outlet`, and unknown `measurand` or `phase` drops the reading; an omitted measurand defaults to `Energy.Active.Import.Register`; invalid values and values over 1e18 in magnitude are skipped. |
| RemoteStartTransaction | CSMS | Implemented | `RemoteStartTransactionCommand` | `OcppService.RequestStartTransaction`: sends a generated 20-character central token as `idTag` for the authorization user, expiring after `duration_seconds`; `authorization_user_id` must be a valid non-empty GUID belonging to the station, `duration_seconds` positive and within date range, `evse_id` unset, and `connector_id` (when set) ≥ 1; `remote_start_id` is not sent. |
| RemoteStopTransaction | CSMS | Implemented | `RemoteStopTransactionCommand` | `OcppService.RequestStopTransaction`: `transaction_id` must be a positive decimal integer (digits only, 1–2147483647); sent as `transactionId`. |
| Reset | CSMS | Implemented | `ResetCommand` | `OcppService.Reset`: `evse_id` is rejected; `graceful` or an unspecified type maps to `Soft`, `forced` to `Hard`, and `when_idle` is rejected; only `Accepted` succeeds. |
| StartTransaction | Charger | Implemented | `StartTransactionAction` | Always stores the transaction and returns a positive `transactionId`, even for `Invalid` or `Blocked` tags. A retry with the same connector, normalised `idTag`, timestamp and `meterStart` returns the stored ID and status without another authorization check or webhook. Open transactions on the same connector that started no later than the new start are marked `SupersededByNewStart`. Authorization EVSE rules receive `connectorId` as the EVSE ID. |
| StatusNotification | Charger | Implemented | `StatusNotificationAction` | Connector 0 updates the station; any other connector updates or creates a connector row with no EVSE ID. Missing `timestamp` uses server time, timestamps more than 5 minutes ahead are clamped to now, and reports older than the stored status are ignored. `NoError` is stored as no error code. |
| StopTransaction | Charger | Implemented | `StopTransactionAction` | A known open ID ends, sets `EnergyWh` (null and `MeterWentBackwards` when `meterStop` < `meterStart`), defaults reason to `Local`, and maps unknown reason to `Other` while keeping raw text. Repeating the same end changes nothing; a different end sets `ConflictingStop` and keeps the first. An unknown positive ID is stored unmatched with `UnknownTransactionId`. `-1` merges only when a non-blank `idTag` matches exactly one open, unconfirmed, non-superseded candidate that started by then with `meterStart` ≤ `meterStop`; otherwise it stores an unmatched `StopWithoutId` and, when exactly one candidate exists and no `idTag` matched it, flags that candidate as `PossibleMissedStop`. `idTagInfo` is returned only when a non-blank `idTag` is present. |
| UnlockConnector | CSMS | Implemented | `UnlockConnectorCommand` | `Ocpp16Service.UnlockConnector`: `connector_id` ≥ 1; only `Unlocked` succeeds (`UnlockFailed` and `NotSupported` fail). |

Transaction storage, retry keys, review reasons and lifecycle webhooks are described in
[CSMS Service → Registration, tokens and transactions](documentation/csms-service.md#registration-tokens-and-transactions).
On a newly ended transaction, any central start or stop token is marked blocked.

### Firmware Management Profile

| Message | Sender | Status | Handler | Limits / gRPC call |
|---|---|---|---|---|
| GetDiagnostics | CSMS | Missing | — | — |
| DiagnosticsStatusNotification | Charger | Missing | — | — |
| FirmwareStatusNotification | Charger | Missing | — | — |
| UpdateFirmware | CSMS | Missing | — | — |

### Local Auth List Management Profile

| Message | Sender | Status | Handler | Limits / gRPC call |
|---|---|---|---|---|
| GetLocalListVersion | CSMS | Missing | — | — |
| SendLocalList | CSMS | Missing | — | — |

### Reservation Profile

| Message | Sender | Status | Handler | Limits / gRPC call |
|---|---|---|---|---|
| CancelReservation | CSMS | Missing | — | — |
| ReserveNow | CSMS | Missing | — | — |

### Smart Charging Profile

| Message | Sender | Status | Handler | Limits / gRPC call |
|---|---|---|---|---|
| ClearChargingProfile | CSMS | Missing | — | — |
| GetCompositeSchedule | CSMS | Missing | — | — |
| SetChargingProfile | CSMS | Missing | — | — |

### Remote Trigger Profile

| Message | Sender | Status | Handler | Limits / gRPC call |
|---|---|---|---|---|
| TriggerMessage | CSMS | Missing | — | — |

## Command RPCs

Every command RPC returns the correlation id of the submitted CALL before the charger
replies; the outcome is recorded in the command audit and read with
`OcppService.FetchExecutedCommands`. Routing, validation and error mapping are described in
[Message Flows → Command audit](documentation/message-flows.md#command-audit),
[Message Flows → OCPP 1.6](documentation/message-flows.md#ocpp-16) and
[CSMS Service → gRPC mapping](documentation/csms-service.md#grpc-mapping).

`Ocpp16Service` command calls target OCPP 1.6 only and refuse a charger connected with another
protocol; `ListStoredConfiguration` only reads stored rows and does not contact the charger.
`OcppService.RequestStartTransaction`, `RequestStopTransaction` and `Reset` follow the
charger's negotiated protocol, so they send 1.6 commands to an `ocpp1.6` charger and 2.0.1
commands to an `ocpp2.0.1` charger.

## Configuration and AuthorizationKey

Stored configuration keys live per charging station in `core_ocpp16_configuration_keys`;
pending changes live in `core_ocpp16_pending_configuration_changes`. Reply handling,
pending-change pruning, stored-key limits and `ListStoredConfiguration` are described in
[Message Flows → Stored configuration](documentation/message-flows.md#stored-configuration).

`AuthorizationKey` rotation, the `replace_pending` lockout risk and pending-key promotion are
described in
[Charger Authentication → Key rotation (OCPP 1.6)](documentation/charger-authentication.md#key-rotation-ocpp-16).
The `AuthorizationKey` value is never stored in the configuration tables, returned by
`ListStoredConfiguration` or logged.

## Summary

| Bucket | Total | Implemented | Missing |
|---|---|---|---|
| Charger → CSMS (Actions) | 10 | 8 | 2 |
| CSMS → Charger (Commands) | 19 | 8 | 11 |
| **Overall** | **29** | **16** | **13** |

Totals count directions: the OCPP 1.6 feature table has 28 message names, and `DataTransfer`
is counted in both directions because the specification allows both; only charger → CSMS is
implemented. All 16 implemented directions are in the Core profile; the 13 missing
directions cover all five optional profiles and CSMS → charger `DataTransfer`.
