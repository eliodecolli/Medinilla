using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging;
using System.Net.WebSockets;

namespace Medinilla.Gateway;

internal sealed class ChargerSocket : IAsyncDisposable
{
    private readonly ILogger<ChargerSocket> _logger;
    private readonly IChargerIngress _ingress;
    private readonly ConnectionRegistry _registry;
    private readonly IOcppMessageQueue _queue;
    private readonly CancellationTokenSource _cts;

    private WebSocket? _webSocket;
    private string? _clientIdentifier;
    private ChargerSession? _session;
    private Task? _sweepTask;

    // Identifies this socket among successive connections of the same charger.
    private readonly Guid _connectionId = Guid.NewGuid();

    private bool _disposed;
    private bool _registered;
    private int _ended;

    // serialises socket writes; deliveries arrive from the connection registry
    private readonly SemaphoreSlim _sendLock;

    public ChargerSocket(
        ILogger<ChargerSocket> logger,
        IChargerIngress ingress,
        ConnectionRegistry registry,
        IOcppMessageQueue queue)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ingress = ingress ?? throw new ArgumentNullException(nameof(ingress));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));

        _cts = new CancellationTokenSource();
        _sendLock = new SemaphoreSlim(1, 1);
    }

    private bool IsConnectionOpen()
    {
        return (_webSocket is not null) && _webSocket.State == WebSocketState.Open;
    }

    internal async Task<bool> WriteAsync(byte[] frame)
    {
        var session = _session;
        if (session is null || !IsConnectionOpen())
        {
            return false;
        }

        return await Apply(session, _queue.FromCore(frame));
    }

    private async Task<bool> WriteRawAsync(byte[] frame)
    {
        if (!IsConnectionOpen())
        {
            return false;
        }

        await _sendLock.WaitAsync();
        try
        {
            if (!IsConnectionOpen())
            {
                return false;
            }

            await _webSocket!.SendAsync(frame, WebSocketMessageType.Text, true, _cts.Token);
            return true;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task<bool> Apply(ChargerSession session, OcppQueueActions actions)
    {
        foreach (var frame in actions.ToCore)
        {
            await _ingress.FrameAsync(session, frame);
        }

        var delivered = true;
        foreach (var frame in actions.ToCharger)
        {
            delivered &= await WriteRawAsync(frame);
        }

        return delivered;
    }

    private async Task SweepLoopAsync(ChargerSession session)
    {
        if (_queue.SweepInterval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(_queue.SweepInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token))
            {
                try
                {
                    await Apply(session, _queue.Sweep());
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[{ClientId}] Failed to apply OCPP-J sweep", _clientIdentifier);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task StopSweepAsync()
    {
        var sweepTask = _sweepTask;
        if (sweepTask is null)
        {
            return;
        }

        try
        {
            await sweepTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<byte[]?> WebSocketResponse()
    {
        var buffer = new byte[5000];
        var segment = new ArraySegment<byte>(buffer);
        var messageBuffer = new List<byte>(); // To store the complete message

        if (_webSocket is null)
        {
            throw new InvalidOperationException($"{_clientIdentifier}: WebSocket is not defined.");
        }

        try
        {
            WebSocketReceiveResult result;
            do
            {
                // Receive a frame
                result = await _webSocket.ReceiveAsync(segment, _cts.Token);

                if (result.CloseStatus.HasValue)
                {
                    _logger.LogWarning("[{ClientId}] WS connection has been closed. {Status}:{Description}",
                        _clientIdentifier, result.CloseStatus.Value, result.CloseStatusDescription);
                    return null;
                }

                // Add the received data to our message buffer
                messageBuffer.AddRange([.. segment.AsSpan(0, result.Count)]);

                // Continue until we've received the entire message
            } while (!result.EndOfMessage);

            return [.. messageBuffer];
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (WebSocketException)
        {
            // websocket probably closed up on us unexpectedly
            return null;
        }
    }

    private async Task EndAsync()
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
        {
            return;
        }

        var session = _session;
        if (session is null || !_registered)
        {
            return;
        }

        _registry.Remove(session.ChargerId, session.ConnectionId);

        try
        {
            await Apply(session, _queue.Close());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientId}] Failed to publish queued call errors", _clientIdentifier);
        }

        try
        {
            await _ingress.DisconnectAsync(session);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientId}] Failed to publish ClientDisconnect", _clientIdentifier);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (!_cts.IsCancellationRequested)
            {
                _cts.Cancel();
            }

            await StopSweepAsync();
            await EndAsync();

            if (_webSocket != null)
            {
                if (_webSocket.State == WebSocketState.Open)
                {
                    await _webSocket.CloseAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "Service disposing",
                        CancellationToken.None);
                }
                _webSocket.Dispose();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{ClientId}] Error during service disposal", _clientIdentifier ?? "<unknown>");
        }
        finally
        {
            _sendLock.Dispose();
            _cts.Dispose();
        }
    }

    public async Task Consume(WebSocket webSocket, string clientIdentifier, string protocol)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ChargerSocket));
        }

        _webSocket = webSocket ?? throw new ArgumentNullException(nameof(webSocket));
        _clientIdentifier = clientIdentifier ?? throw new ArgumentNullException(nameof(clientIdentifier));
        if (protocol is null)
        {
            throw new ArgumentNullException(nameof(protocol));
        }

        var session = new ChargerSession(
            clientIdentifier,
            _connectionId.ToString(),
            protocol);
        _session = session;

        _registry.Register(session.ChargerId, session.ConnectionId, this);
        _registered = true;

        // Tell Core only after the connection is registered, so anything Core
        // sends once it knows about the connection can be delivered to this socket.
        await _ingress.ConnectAsync(session);
        _sweepTask = SweepLoopAsync(session);

        while (!_cts.Token.IsCancellationRequested && IsConnectionOpen())
        {
            if (_webSocket.CloseStatus.HasValue)
            {
                _logger.LogWarning(
                    "[{ClientId}] WS connection closed. {Status}:{Description}",
                    clientIdentifier, _webSocket.CloseStatus.Value,
                    _webSocket.CloseStatusDescription);
                break;
            }

            var received = await WebSocketResponse();
            if (received != null)
            {
                _logger.LogInformation(
                    "[{ClientId}] Received {ByteCount} bytes",
                    clientIdentifier, received.Length);

                try
                {
                    await Apply(session, _queue.FromCharger(received));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[{ClientId}] Error forwarding frame — dropping.", clientIdentifier);
                }
            }
        }

        await _cts.CancelAsync();
        await StopSweepAsync();
        await EndAsync();
    }
}
