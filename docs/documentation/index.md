---
title: Message Queueing
description: How OCPP traffic moves between the WebApi hosts and the CSMS over Redis.
sidebar_position: 1
---

# Message Queueing

OCPP 2.0.1 and 1.6J chargers hold a WebSocket against a `Medinilla.Core.WebApi` instance (or the single-process `Medinilla.Monolith`). Each `ChargerSocket` owns one per-socket call queue from `Medinilla.Sequencing` in the gateway process. Protocol handling lives in the kernel and protocol modules, hosted by `Medinilla.Core.Service` (the CSMS) or in-process inside `Medinilla.Monolith`. With the Redis transport, Redis lists carry traffic between the gateway and the CSMS, the gateway owns charger routes in Redis, and a Redis stream carries webhook events to the webhooks host; the `Medinilla.Transport.InProcess` transport wires the same transport ports in memory for a single-replica monolith.

## Documents

| Page | Contents |
| --- | --- |
| [Architecture](./architecture.md) | Kernel and modules, processes, queues, Redis keys, reply addressing |
| [Components](./components.md) | Components, dependency rules, background work, host compositions |
| [Contracts](./contracts.md) | Proto envelopes, credential messages, parsing and delivery |
| [Transport](./transport.md) | `IMessagePublisher` / `IReceiver`, Redis queue primitives and connections |
| [Instance Identity](./instance-identity.md) | `IInstanceIdentifier`, delivery channel naming |
| [Routing Table](./routing-table.md) | `BaseOcppRoutingTable`, keys, TTL, in-memory table |
| [Redis Delivery](./redis-delivery.md) | `RedisDeliveryReader` + `RedisDeliveryWorker` |
| [Gateway](./gateway.md) | `ChargerSocket`, `ConnectionRegistry`, endpoint, subprotocol choice |
| [Charger Authentication](./charger-authentication.md) | gRPC provisioning, HTTP Basic check, status codes, trusted proxies, Redis credential cache, OCPP 1.6 key rotation |
| [Sequencing](./sequencing.md) | `Medinilla.Sequencing`, per-socket queue, timeouts, disconnect |
| [CSMS Service](./csms-service.md) | `RedisWorkQueueWorker`, `CoreMessageDispatcher`, `OcppCallRouter`, command audit, transactions, gRPC mapping |
| [Message Flows](./message-flows.md) | Step-by-step sequences for OCPP 2.0.1 and 1.6 |
| [Configuration](./configuration.md) | Config keys and DI registration |
| [OCPP 2.0.1 Coverage](../ocpp-coverage.md) | OCPP 2.0.1 use cases, functional blocks, actions, commands, summary |
| [OCPP 1.6 Coverage](../ocpp-1.6-coverage.md) | OCPP 1.6 feature profiles, actions, commands, command RPCs, configuration keys |

## Projects

| Component / host | Role |
| --- | --- |
| `Medinilla.Core.Abstractions` | Kernel ports, credential and sequencing contracts, OCPP-J framing, event protos |
| `Medinilla.Core` | Protocol-free kernel: domain model, DbContext, shared services, events, call router |
| `Medinilla.Logging` | Shared Serilog defaults (`logging.json`): console and Loki sinks, levels |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 actions, commands, DTOs, module models/services and interfaces |
| `Medinilla.Core.Ocpp16` | OCPP 1.6 actions, commands, DTOs, configuration, module models/services and interfaces |
| `Medinilla.Persistence` | EF migrations and design-time factory |
| `Medinilla.Gateway` | Charger WebSocket endpoint, sockets, connection registry and authentication |
| `Medinilla.Sequencing` | Per-socket OCPP-J message queue and options |
| `Medinilla.Transport.Redis` | Redis queues, streams, charger routes, routing and credential state, event feed and workers |
| `Medinilla.Transport.InProcess` | Single-replica in-memory transport |
| `Medinilla.Transport.Webhooks` | Webhook delivery, signing and subscriptions |
| `Medinilla.Adapters.Grpc` | gRPC services (commands for both protocols, queries, provisioning) and mappings |
| `Medinilla.Adapters.Grpc.Contracts` | gRPC protos |
| `Medinilla.Core.WebApi` | Gateway host (WebSocket on 5033) |
| `Medinilla.Core.Service` | Core host (gRPC on 5005) |
| `Medinilla.Webhooks.Service` | Webhook delivery worker host |
| `Medinilla.Monolith` | Single-replica host (WebSocket 5033, gRPC 5005) |

See [Architecture](./architecture.md#kernel-and-modules) for the kernel and module structure and keyed
protocol registration, and [Components](./components.md) for entry points and host compositions.
