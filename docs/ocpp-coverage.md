# OCPP 2.0.1 Coverage

**NOTE**: This document is AI-generated based on a cross-reference between the actual source code and the official OCPP 2.0.1 documentation. While it aims to be as precise as possible, the main purpose of this is to keep track of currently touched features.

---

Medinilla is a CSMS. **Actions** are messages received from the charger
(`src/Core/Medinilla.Core.Ocpp201/Actions/Ocpp201/`); **Commands** are messages sent to the
charger (`src/Core/Medinilla.Core.Ocpp201/Commands/Ocpp201/`). Both are keyed services under
`OcppProtocols.Ocpp201`; see [Architecture](documentation/architecture.md#kernel-and-modules) for the
kernel and module structure.

The OCPP 2.0.1 specification (Part 2, Edition 2, 2022-12-15) is organised into
**functional blocks** (A through P). The Application Guide defines a minimum
set of use cases that must be implemented for OCPP 2.0.1 compliance — see
[Base implementation reference](#base-implementation-reference) below. The
complete per-message catalogue is in the bottom tables.

Source: `docs/OCPP-2.0.1_part2_specification_edition2.pdf`. For OCPP 1.6J, see
[OCPP 1.6 Coverage](ocpp-1.6-coverage.md).

## Base implementation reference

Use cases the OCPP 2.0.1 Application Guide requires for compliance, mapped to
the messages they need.

### Charging Station Bootup

| Use case | Message(s) | Status |
|---|---|---|
| B01 - Cold Boot Charging Station | BootNotification | Implemented |
| B02 - Cold Boot - Pending | BootNotification | **Partial** — `BootNotification` never returns `Pending` |
| B03 - Cold Boot - Rejected | BootNotification | Implemented |
| B04 - Offline Behavior Idle Charging Station | StatusNotification | Implemented |

### Charging Station Configuration

| Use case | Message(s) | Status |
|---|---|---|
| B05 - Set Variables | SetVariables | Implemented |
| B06 - Get Variables | GetVariables | Implemented |
| B07 - Get Base Report | GetBaseReport, NotifyReport | Implemented |

### Charging Station Reset

| Use case | Message(s) | Status |
|---|---|---|
| B11 - Reset - Without Ongoing Transaction | Reset | Implemented |
| B12 - Reset - With Ongoing Transaction | Reset | Implemented |

### Authorization Options (one of C01, C02, C04)

| Use case | Message(s) | Status |
|---|---|---|
| C01 - EV Driver Authorization using RFID | Authorize | Implemented |

### Remote Control

| Use case | Message(s) | Status |
|---|---|---|
| F01 - Remote Start Transaction - Cable Plugin First | RequestStartTransaction | Implemented |
| F02 - Remote Start Transaction - Remote Start First | RequestStartTransaction | Implemented |
| F03 - Remote Stop Transaction | RequestStopTransaction | Implemented |

### Transaction Mechanism

| Use case | Message(s) | Status |
|---|---|---|
| E01 - Start Transaction options (one of S1–S6) | TransactionEvent, Authorize | Implemented |
| E02 - Start Transaction - Cable Plugin First | TransactionEvent | Implemented |
| E03 - Start Transaction - IdToken First | TransactionEvent, Authorize | Implemented |
| E05 - Start Transaction - Id not Accepted | TransactionEvent | Implemented |
| E06 - Stop Transaction options (one of S1–S6) | TransactionEvent | Implemented |
| E07 - Transaction locally stopped by IdToken | TransactionEvent | Implemented |
| E08 - Transaction stopped while Charging Station is offline | TransactionEvent | Implemented |
| One of E09–E13 | TransactionEvent | Implemented |

### Availability

| Use case | Message(s) | Status |
|---|---|---|
| G01 - Status Notification | StatusNotification | Implemented |
| G03 - Change Availability EVSE/Connector | ChangeAvailability | **Missing** |
| G04 - Change Availability Charging Station | ChangeAvailability | **Missing** |

### Monitoring Events

| Use case | Message(s) | Status |
|---|---|---|
| G05 - Lock Failure | NotifyEvent | **Missing** |
| N07 - Alert Event | NotifyEvent | **Missing** |

### Transaction related Meter values

| Use case | Message(s) | Status |
|---|---|---|
| J02 - Sending transaction related Meter Values | TransactionEvent (with `meterValue`) | Implemented |

### Data Transfer

| Use case | Message(s) | Status |
|---|---|---|
| P01 - Data Transfer to the Charging Station | DataTransfer | **Missing** |
| P02 - Data Transfer to the CSMS | DataTransfer | **Missing** |

**Base compliance result: 22 of 29 listed use cases are implemented, 1 is partial
(B02), and 6 are missing.** The missing ones are G03/G04
(ChangeAvailability), G05 (Lock Failure), N07 (Alert Event), and P01/P02
(Data Transfer).

Extra messages implemented beyond the base: Heartbeat (G02),
SecurityEventNotification (A04).

`Authorize` rejects requests carrying `Certificate` or `ISO15118CertificateHashData` with
`NotSupported`. `SecurityEventNotification` logs and acknowledges only. `Heartbeat` returns
server time without storing state. Handler limits and command RPCs are in
[Message Flows](documentation/message-flows.md) and
[CSMS Service → gRPC mapping](documentation/csms-service.md#grpc-mapping).

## Functional blocks

| Block | Use cases | Medinilla coverage |
|---|---|---|
| A. Security | A01–A05 | **Partial** — `SecurityEventNotification` (A04) only |
| B. Provisioning | B01–B12 | **Partial** — BootNotification (B01–B03; B02 never returns Pending), StatusNotification (B04), SetVariables (B05), GetVariables (B06), GetBaseReport/NotifyReport (B07), Reset (B11–B12) |
| C. Authorization | C01–C16 | **Partial** — Authorize (C01) only |
| D. LocalAuthorizationList Management | D01–D02 | **None** |
| E. Transactions | E01–E15 | **Partial** — TransactionEvent (E01–E08, one of E09–E13) |
| F. RemoteControl | F01–F06 | **Partial** — RequestStartTransaction (F01–F02), RequestStopTransaction (F03) |
| G. Availability | G01–G05 | **Partial** — Heartbeat (G02), StatusNotification (G01); ChangeAvailability (G03–G04) and NotifyEvent (G05) missing |
| H. Reservation | H01–H04 | **None** |
| I. TariffAndCost | I01–I06 | **None** |
| J. MeterValues | J01–J03 | **Partial** — J02 covered via TransactionEvent; standalone `MeterValues` not supported |
| K. SmartCharging | K01–K17 | **None** |
| L. FirmwareManagement | L01–L04 | **None** |
| M. ISO 15118 Certificate Management | M01–M06 | **None** |
| N. Diagnostics | N01–N10 | **None** |
| O. DisplayMessage | O01–O06 | **None** |
| P. DataTransfer | P01–P02 | **None** |

**7 of 16 blocks are partial. 9 of 16 are not started.** None are complete.

## Charger → CSMS (Actions)

| # | OCPP 2.0.1 message | Functional block | Spec section | Status |
|---|---|---|---|---|
| 1 | Authorize | C. Authorization | p. 353 | Implemented |
| 2 | BootNotification | B. Provisioning | p. 353 | Implemented |
| 3 | ClearedChargingLimit | K. SmartCharging | p. 356 | Missing |
| 4 | FirmwareStatusNotification | L. FirmwareManagement | p. 359 | Missing |
| 5 | Get15118EVCertificate | M. ISO 15118 CertMgmt | p. 360 | Missing |
| 6 | GetCertificateStatus | M. ISO 15118 CertMgmt | p. 361 | Missing |
| 7 | Heartbeat | G. Availability | p. 366 | Implemented |
| 8 | LogStatusNotification | N. Diagnostics | p. 367 | Missing |
| 9 | MeterValues | J. MeterValues | p. 367 | Missing |
| 10 | NotifyChargingLimit | K. SmartCharging | p. 367 | Missing |
| 11 | NotifyCustomerInformation | N. Diagnostics | p. 368 | Missing |
| 12 | NotifyDisplayMessages | O. DisplayMessage | p. 368 | Missing |
| 13 | NotifyEVChargingNeeds | K. SmartCharging | p. 369 | Missing |
| 14 | NotifyEVChargingSchedule | K. SmartCharging | p. 369 | Missing |
| 15 | NotifyEvent | N. Diagnostics | p. 370 | Missing |
| 16 | NotifyMonitoringReport | N. Diagnostics | p. 370 | Missing |
| 17 | NotifyReport | B. Provisioning | p. 371 | Implemented |
| 18 | PublishFirmwareStatusNotification | L. FirmwareManagement | p. 372 | Missing |
| 19 | ReportChargingProfiles | K. SmartCharging | p. 372 | Missing |
| 20 | ReservationStatusUpdate | H. Reservation | p. 374 | Missing |
| 21 | SecurityEventNotification | A. Security | p. 375 | Implemented |
| 22 | SignCertificate | M. ISO 15118 CertMgmt | p. 380 | Missing |
| 23 | StatusNotification | G. Availability | p. 380 | Implemented |
| 24 | TransactionEvent | E. Transactions | p. 381 | Implemented |

## CSMS → Charger (Commands)

| # | OCPP 2.0.1 message | Functional block | Spec section | Status |
|---|---|---|---|---|
| 1 | CancelReservation | H. Reservation | p. 354 | Missing |
| 2 | CertificateSigned | M. ISO 15118 CertMgmt | p. 354 | Missing |
| 3 | ChangeAvailability | G. Availability | p. 355 | Missing |
| 4 | ClearCache | C. Authorization | p. 355 | Missing |
| 5 | ClearChargingProfile | K. SmartCharging | p. 356 | Missing |
| 6 | ClearDisplayMessage | O. DisplayMessage | p. 356 | Missing |
| 7 | ClearVariableMonitoring | N. Diagnostics | p. 357 | Missing |
| 8 | CostUpdated | I. TariffAndCost | p. 357 | Missing |
| 9 | CustomerInformation | N. Diagnostics | p. 358 | Missing |
| 10 | DataTransfer | P. DataTransfer | p. 358 | Missing |
| 11 | DeleteCertificate | M. ISO 15118 CertMgmt | p. 359 | Missing |
| 12 | GetBaseReport | B. Provisioning | p. 360 | Implemented |
| 13 | GetChargingProfiles | K. SmartCharging | p. 361 | Missing |
| 14 | GetCompositeSchedule | K. SmartCharging | p. 362 | Missing |
| 15 | GetDisplayMessages | O. DisplayMessage | p. 362 | Missing |
| 16 | GetInstalledCertificateIds | M. ISO 15118 CertMgmt | p. 363 | Missing |
| 17 | GetLocalListVersion | D. LocalAuthList Mgmt | p. 363 | Missing |
| 18 | GetLog | N. Diagnostics | p. 363 | Missing |
| 19 | GetMonitoringReport | N. Diagnostics | p. 364 | Missing |
| 20 | GetReport | B. Provisioning | p. 365 | Missing |
| 21 | GetTransactionStatus | E. Transactions | p. 365 | Missing |
| 22 | GetVariables | B. Provisioning | p. 366 | Implemented |
| 23 | InstallCertificate | M. ISO 15118 CertMgmt | p. 366 | Missing |
| 24 | PublishFirmware | L. FirmwareManagement | p. 371 | Missing |
| 25 | RequestStartTransaction | F. RemoteControl | p. 373 | Implemented |
| 26 | RequestStopTransaction | F. RemoteControl | p. 373 | Implemented |
| 27 | ReserveNow | H. Reservation | p. 374 | Missing |
| 28 | Reset | B. Provisioning | p. 375 | Implemented |
| 29 | SendLocalList | D. LocalAuthList Mgmt | p. 375 | Missing |
| 30 | SetChargingProfile | K. SmartCharging | p. 376 | Missing |
| 31 | SetDisplayMessage | O. DisplayMessage | p. 377 | Missing |
| 32 | SetMonitoringBase | N. Diagnostics | p. 377 | Missing |
| 33 | SetMonitoringLevel | N. Diagnostics | p. 378 | Missing |
| 34 | SetNetworkProfile | B. Provisioning | p. 379 | Missing |
| 35 | SetVariableMonitoring | N. Diagnostics | p. 379 | Missing |
| 36 | SetVariables | B. Provisioning | p. 379 | Implemented |
| 37 | TriggerMessage | F. RemoteControl | p. 382 | Missing |
| 38 | UnlockConnector | F. RemoteControl | p. 383 | Missing |
| 39 | UnpublishFirmware | L. FirmwareManagement | p. 383 | Missing |
| 40 | UpdateFirmware | L. FirmwareManagement | p. 384 | Missing |

## Summary

| Bucket | Total | Implemented | Missing |
|---|---|---|---|
| Charger → CSMS (Actions) | 24 | 7 | 17 |
| CSMS → Charger (Commands) | 40 | 6 | 34 |
| **Overall** | **64** | **13** | **51** |

