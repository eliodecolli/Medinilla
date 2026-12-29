---
title: Message Queueing
description: How OCPP traffic moves between the WebApi hosts and the CSMS over Redis.
sidebar_position: 1
---

# Message Queueing

OCPP chargers hold a WebSocket against a `Medinilla.Core.WebApi` instance (or the single-process `Medinilla.Monolith`). Each `ChargerSocket` owns one per-socket call queue from `Medinilla.Sequencing` in the gateway process. Protocol handling lives in `Medinilla.Core.Service` (the CSMS), or in-process inside `Medinilla.Monolith`. With the Redis transport, Redis lists carry traffic between the gateway and the CSMS, the gateway owns charger routes in Redis, and a Redis stream carries webhook events to the webhooks host; the `Medinilla.Transport.InProcess` transport wires the same ports in memory for a single-replica monolith.

## Documents

| Page | Contents |
| --- | --- |
| [Architecture](./architecture.md) | Kernel and modules, processes, queues, naming scheme |
| [Components](./components.md) | Components, entry points, host compositions |
| [Contracts](./contracts.md) | Proto envelopes and enums |
| [Transport](./transport.md) | `IMessagePublisher` / `IReceiver`, Redis connections |
| [Instance Identity](./instance-identity.md) | `IInstanceIdentifier`, delivery channel naming |
| [Routing Table](./routing-table.md) | `BaseOcppRoutingTable`, keys and TTL |
| [Redis Delivery](./redis-delivery.md) | `RedisDeliveryReader` + `RedisDeliveryWorker` |
| [Gateway](./gateway.md) | `ChargerSocket`, `ConnectionRegistry`, endpoint |
| [Charger Authentication](./charger-authentication.md) | gRPC provisioning, HTTP Basic check, status codes, trusted proxies, Redis credential cache |
| [Sequencing](./sequencing.md) | `Medinilla.Sequencing`, per-socket queue, timeouts |
| [CSMS Service](./csms-service.md) | `RedisWorkQueueWorker`, `CoreMessageDispatcher`, `OcppCallRouter` |
| [Message Flows](./message-flows.md) | Step-by-step sequences |
| [Configuration](./configuration.md) | Config keys and DI registration |

## Projects

| Component / host | Role |
| --- | --- |
| `Medinilla.Core.Abstractions` | Kernel ports, credential contracts, OCPP-J framing, event protos |
| `Medinilla.Core` | Protocol-free kernel: domain model, DbContext, shared services, events, call router |
| `Medinilla.Core.Ocpp201` | OCPP 2.0.1 actions, commands, DTOs and module models/services |
| `Medinilla.Core.Ocpp16` | OCPP 1.6 actions, DTOs and profile |
| `Medinilla.Persistence` | EF migrations and design-time factory |
| `Medinilla.Gateway` | Charger WebSocket endpoint, sockets, connection registry |
| `Medinilla.Sequencing` | Per-socket OCPP-J message queue and options |
| `Medinilla.Transport.Redis` | Redis queues, streams, charger routes, routing state and workers |
| `Medinilla.Transport.InProcess` | Single-replica in-memory transport |
| `Medinilla.Transport.Webhooks` | Webhook delivery |
| `Medinilla.Adapters.Grpc` | gRPC services (commands, queries, provisioning) and mappings |
| `Medinilla.Adapters.Grpc.Contracts` | gRPC protos |
| `Medinilla.Core.WebApi` | Gateway host (WebSocket on 5033) |
| `Medinilla.Core.Service` | Core host (gRPC on 5005) |
| `Medinilla.Webhooks.Service` | Webhook delivery worker host |
| `Medinilla.Monolith` | Single-replica host (WebSocket 5033, gRPC 5005) |

See [Architecture](./architecture.md#kernel-and-modules) for the kernel and module structure and keyed
protocol registration, and [Components](./components.md) for entry points and host compositions.
