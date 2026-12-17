using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Medinilla.Sequencing;

internal sealed class ConnectionSequencer
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ServiceDescriptor _innerIngressDescriptor;
    private readonly ServiceDescriptor _innerConnectionsDescriptor;
    // Singleton originals are created once from the root provider, so they keep their own state.
    private readonly Lazy<IChargerIngress>? _singletonIngress;
    private readonly Lazy<IChargerConnections>? _singletonConnections;
    private readonly OcppJSequencingOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ConnectionSequencer> _logger;
    private readonly ConcurrentDictionary<(string ChargerId, string ConnectionId), ConnectionState> _states = new();

    public ConnectionSequencer(
        IServiceProvider rootProvider,
        IServiceScopeFactory scopeFactory,
        ServiceDescriptor innerIngressDescriptor,
        ServiceDescriptor innerConnectionsDescriptor,
        OcppJSequencingOptions options,
        TimeProvider timeProvider,
        ILogger<ConnectionSequencer> logger)
    {
        _scopeFactory = scopeFactory;
        _innerIngressDescriptor = innerIngressDescriptor;
        _innerConnectionsDescriptor = innerConnectionsDescriptor;
        if (innerIngressDescriptor.Lifetime == ServiceLifetime.Singleton)
        {
            _singletonIngress = new(() => (IChargerIngress)InstantiateOriginal(rootProvider, innerIngressDescriptor));
        }

        if (innerConnectionsDescriptor.Lifetime == ServiceLifetime.Singleton)
        {
            _singletonConnections = new(() => (IChargerConnections)InstantiateOriginal(rootProvider, innerConnectionsDescriptor));
        }
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        var key = (session.ChargerId, session.ConnectionId);
        var state = new ConnectionState(session);
        _states[key] = state;

        await IngressConnectAsync(session, ct);
    }

    public async Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
    {
        if (!_states.TryGetValue((session.ChargerId, session.ConnectionId), out var state))
        {
            await IngressFrameAsync(session, frame, ct);
            return;
        }

        if (!OcppJFrame.TryReadHeader(frame, out var header))
        {
            await IngressFrameAsync(session, frame, ct);
            return;
        }

        switch (header.Kind)
        {
            case OcppJMessageKind.Call:
                var forwardDirect = false;
                var queueFull = false;
                var removed = false;
                var now = _timeProvider.GetUtcNow();

                lock (state)
                {
                    if (state.Removed)
                    {
                        removed = true;
                    }
                    else if (state.InboundId is null)
                    {
                        state.InboundId = header.Id;
                        state.InboundSince = now;
                        forwardDirect = true;
                    }
                    else if (state.Inbound.Count < _options.InboundQueueLimit)
                    {
                        state.Inbound.Enqueue(new QueuedFrame(frame, header.Id));
                    }
                    else
                    {
                        queueFull = true;
                    }
                }

                if (removed)
                {
                    return;
                }

                if (forwardDirect)
                {
                    await IngressFrameAsync(session, frame, ct);
                }
                else if (queueFull)
                {
                    await ConnectionsSendAsync(
                        session.ChargerId,
                        session.ConnectionId,
                        OcppJFrame.BuildCallError(header.Id, "Inbound queue full."),
                        ct);
                }

                return;

            case OcppJMessageKind.CallResult:
            case OcppJMessageKind.CallError:
                QueuedFrame? nextOutbound = null;
                var matched = false;
                var stateRemoved = false;
                var replyNow = _timeProvider.GetUtcNow();

                lock (state)
                {
                    if (state.Removed)
                    {
                        stateRemoved = true;
                    }
                    else if (string.Equals(state.OutboundId, header.Id, StringComparison.Ordinal))
                    {
                        state.OutboundId = null;
                        state.OutboundSince = default;

                        if (state.Outbound.Count > 0)
                        {
                            var next = state.Outbound.Dequeue();
                            state.OutboundId = next.Id;
                            state.OutboundSince = replyNow;
                            nextOutbound = next;
                        }

                        matched = true;
                    }
                }

                if (stateRemoved)
                {
                    return;
                }

                if (!matched)
                {
                    _logger.LogWarning(
                        "[{ClientId}] Dropping unmatched reply {MessageId} from charger",
                        session.ChargerId,
                        header.Id);
                    return;
                }

                try
                {
                    await IngressFrameAsync(session, frame, ct);
                }
                finally
                {
                    if (nextOutbound is { } next)
                    {
                        await ConnectionsSendAsync(
                            session.ChargerId,
                            session.ConnectionId,
                            next.Frame,
                            ct);
                    }
                }

                return;
        }
    }

    public async Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
    {
        if (!_states.TryGetValue((chargerId, connectionId), out var state))
        {
            return await ConnectionsSendAsync(chargerId, connectionId, frame, ct);
        }

        if (!OcppJFrame.TryReadHeader(frame, out var header))
        {
            return await ConnectionsSendAsync(chargerId, connectionId, frame, ct);
        }

        switch (header.Kind)
        {
            case OcppJMessageKind.Call:
                var sendDirect = false;
                var removed = false;
                var now = _timeProvider.GetUtcNow();

                lock (state)
                {
                    if (state.Removed)
                    {
                        removed = true;
                    }
                    else if (state.OutboundId is null)
                    {
                        state.OutboundId = header.Id;
                        state.OutboundSince = now;
                        sendDirect = true;
                    }
                    else
                    {
                        state.Outbound.Enqueue(new QueuedFrame(frame, header.Id));
                    }
                }

                if (removed)
                {
                    return false;
                }

                if (!sendDirect)
                {
                    return true;
                }

                return await ConnectionsSendAsync(chargerId, connectionId, frame, ct);

            case OcppJMessageKind.CallResult:
            case OcppJMessageKind.CallError:
                QueuedFrame? nextInbound = null;
                var matched = false;
                var stateRemoved = false;
                var replyNow = _timeProvider.GetUtcNow();

                lock (state)
                {
                    if (state.Removed)
                    {
                        stateRemoved = true;
                    }
                    else if (string.Equals(state.InboundId, header.Id, StringComparison.Ordinal))
                    {
                        state.InboundId = null;
                        state.InboundSince = default;

                        if (state.Inbound.Count > 0)
                        {
                            var next = state.Inbound.Dequeue();
                            state.InboundId = next.Id;
                            state.InboundSince = replyNow;
                            nextInbound = next;
                        }

                        matched = true;
                    }
                }

                if (stateRemoved)
                {
                    return false;
                }

                if (!matched)
                {
                    _logger.LogWarning(
                        "[{ClientId}] Dropping unmatched reply {MessageId} to charger",
                        chargerId,
                        header.Id);
                    return false;
                }

                var sent = false;
                try
                {
                    sent = await ConnectionsSendAsync(chargerId, connectionId, frame, ct);
                }
                finally
                {
                    if (nextInbound is { } next)
                    {
                        await IngressFrameAsync(state.Session, next.Frame, ct);
                    }
                }

                return sent;
        }

        return await ConnectionsSendAsync(chargerId, connectionId, frame, ct);
    }

    public async Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        var key = (session.ChargerId, session.ConnectionId);
        var outboundIds = new List<string>();

        if (_states.TryGetValue(key, out var state))
        {
            lock (state)
            {
                state.Removed = true;

                if (state.OutboundId is not null)
                {
                    outboundIds.Add(state.OutboundId);
                }

                foreach (var queued in state.Outbound)
                {
                    outboundIds.Add(queued.Id);
                }

                state.InboundId = null;
                state.OutboundId = null;
                state.Inbound.Clear();
                state.Outbound.Clear();
            }

            _states.TryRemove(KeyValuePair.Create(key, state));
        }

        foreach (var id in outboundIds)
        {
            await IngressFrameAsync(
                session,
                OcppJFrame.BuildCallError(id, "Error contacting charging station"),
                ct);
        }

        await IngressDisconnectAsync(session, ct);
    }

    public async Task SweepAsync(CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();
        var timeout = _options.CallTimeout;

        foreach (var state in _states.Values)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            var timedOutInbound = false;
            string? timedOutOutboundId = null;
            QueuedFrame? nextInbound = null;
            QueuedFrame? nextOutbound = null;

            lock (state)
            {
                if (!state.Removed && state.InboundId is not null && now - state.InboundSince >= timeout)
                {
                    timedOutInbound = true;
                    state.InboundId = null;
                    state.InboundSince = default;

                    if (state.Inbound.Count > 0)
                    {
                        var next = state.Inbound.Dequeue();
                        state.InboundId = next.Id;
                        state.InboundSince = now;
                        nextInbound = next;
                    }
                }

                if (!state.Removed && state.OutboundId is not null && now - state.OutboundSince >= timeout)
                {
                    timedOutOutboundId = state.OutboundId;
                    state.OutboundId = null;
                    state.OutboundSince = default;

                    if (state.Outbound.Count > 0)
                    {
                        var next = state.Outbound.Dequeue();
                        state.OutboundId = next.Id;
                        state.OutboundSince = now;
                        nextOutbound = next;
                    }
                }
            }

            if (!timedOutInbound && timedOutOutboundId is null)
            {
                continue;
            }

            try
            {
                if (nextInbound is { } inbound)
                {
                    await IngressFrameAsync(state.Session, inbound.Frame, ct);
                }

                if (timedOutOutboundId is not null)
                {
                    await IngressFrameAsync(
                        state.Session,
                        OcppJFrame.BuildCallError(timedOutOutboundId, "Timed out"),
                        ct);

                    if (nextOutbound is { } outbound)
                    {
                        await ConnectionsSendAsync(
                            state.Session.ChargerId,
                            state.Session.ConnectionId,
                            outbound.Frame,
                            ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "[{ClientId}] Error handing over timed out call",
                    state.Session.ChargerId);
            }
        }
    }

    private Task IngressConnectAsync(ChargerSession session, CancellationToken ct)
        => WithIngressAsync((ingress, token) => ingress.ConnectAsync(session, token), ct);

    private Task IngressFrameAsync(ChargerSession session, byte[] frame, CancellationToken ct)
        => WithIngressAsync((ingress, token) => ingress.FrameAsync(session, frame, token), ct);

    private Task IngressDisconnectAsync(ChargerSession session, CancellationToken ct)
        => WithIngressAsync((ingress, token) => ingress.DisconnectAsync(session, token), ct);

    private Task<bool> ConnectionsSendAsync(
        string chargerId,
        string connectionId,
        byte[] frame,
        CancellationToken ct)
        => WithConnectionsAsync(
            (connections, token) => connections.SendAsync(chargerId, connectionId, frame, token),
            ct);

    private async Task WithIngressAsync(
        Func<IChargerIngress, CancellationToken, Task> call,
        CancellationToken ct)
    {
        if (_singletonIngress is not null)
        {
            await call(_singletonIngress.Value, ct);
            return;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var ingress = (IChargerIngress)InstantiateOriginal(scope.ServiceProvider, _innerIngressDescriptor);
        await call(ingress, ct);
    }

    private async Task<bool> WithConnectionsAsync(
        Func<IChargerConnections, CancellationToken, Task<bool>> call,
        CancellationToken ct)
    {
        if (_singletonConnections is not null)
        {
            return await call(_singletonConnections.Value, ct);
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var connections = (IChargerConnections)InstantiateOriginal(scope.ServiceProvider, _innerConnectionsDescriptor);
        return await call(connections, ct);
    }

    private static object InstantiateOriginal(IServiceProvider serviceProvider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is not null)
        {
            return descriptor.ImplementationInstance;
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return descriptor.ImplementationFactory(serviceProvider);
        }

        if (descriptor.ImplementationType is not null)
        {
            return ActivatorUtilities.CreateInstance(serviceProvider, descriptor.ImplementationType);
        }

        throw new InvalidOperationException(
            $"Cannot resolve the original {descriptor.ServiceType.FullName} registration for sequencing.");
    }

    private sealed class ConnectionState(ChargerSession session)
    {
        public ChargerSession Session { get; } = session;
        public string? InboundId { get; set; }
        public DateTimeOffset InboundSince { get; set; }
        public Queue<QueuedFrame> Inbound { get; } = new();
        public string? OutboundId { get; set; }
        public DateTimeOffset OutboundSince { get; set; }
        public Queue<QueuedFrame> Outbound { get; } = new();
        public bool Removed { get; set; }
    }

    private readonly record struct QueuedFrame(byte[] Frame, string Id);
}
