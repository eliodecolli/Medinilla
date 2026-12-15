using Google.Protobuf;
using Medinilla.Core.SharedContracts.Comms;
using Medinilla.RealTime;
using Medinilla.WebApi.Interfaces;
using System.Net.WebSockets;

namespace Medinilla.Core.WebApi.Services;

public class WebSocketDigestionService : IBasicWebSocketDigestionService
{
    private readonly IConfiguration _config;
    private readonly ILogger<WebSocketDigestionService> _logger;
    private readonly CancellationTokenSource _cts;

    private WebSocket? _webSocket;
    private string? _clientIdentifier;
    private string? _ingressChannelName;

    // Identifies this socket among successive connections of the same charger.
    private readonly Guid _connectionId = Guid.NewGuid();

    private readonly IMessagePublisher _publisher;
    private readonly ISubscriptionReceiver _subscription;
    private readonly IInstanceIdentifier _instance;

    private bool _disposed;
    private bool _subscribed;
    private long _connectedAtUnixMs;

    // serialises socket writes; deliveries arrive from the subscription loop
    private readonly SemaphoreSlim _sendLock;

    public WebSocketDigestionService(
        IConfiguration config,
        ILogger<WebSocketDigestionService> logger,
        IMessagePublisher publisher,
        ISubscriptionReceiver subscription,
        IInstanceIdentifier instance)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _subscription = subscription ?? throw new ArgumentNullException(nameof(subscription));
        _instance = instance ?? throw new ArgumentNullException(nameof(instance));

        _cts = new CancellationTokenSource();
        _sendLock = new SemaphoreSlim(1, 1);
    }

    #region Setup
    private bool IsConnectionOpen()
    {
        return (_webSocket is not null) && _webSocket.State == WebSocketState.Open;
    }
    #endregion

    #region Message Processing
    private async Task SendRaw(byte[] data)
    {
        if (IsConnectionOpen())
        {
            await _sendLock.WaitAsync();
            try
            {
                await _webSocket!.SendAsync(data, WebSocketMessageType.Text, true, _cts.Token);
            }
            finally
            {
                _sendLock.Release();
            }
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

    // WebApi relays opaque packets: it never inspects the OCPP payload.
    private async Task PublishComms(CommsMessageType type, byte[]? payload)
    {
        var envelope = new QueuedMessageRequest
        {
            ClientIdentifier = _clientIdentifier!,
            RoutingKey = _instance.RoutingKey,
            Payload = new Comms
            {
                MessageType = type,
                ClientIdentifier = _clientIdentifier!,
                Payload = payload is null ? ByteString.Empty : ByteString.CopyFrom(payload),
                ConnectionIdentifier = _connectionId.ToString(),
                ConnectedAtUnixMs = _connectedAtUnixMs,
            },
        };

        await _publisher.PublishAsync(_ingressChannelName!, envelope.ToByteArray());

        _logger.LogInformation(
            "[{ClientId}] Comms: Sent {Type} to {Channel}",
            _clientIdentifier,
            Enum.GetName(type),
            _ingressChannelName);
    }

    // Only this socket's deliveries may reach it. Anything addressed to a newer
    // connection for the same charger is dropped; that socket will write its own.
    private async Task OnComms(Comms comms)
    {
        if (!IsConnectionOpen())
        {
            _logger.LogWarning("[{ClientId}] Delivery received after socket closed - dropping", _clientIdentifier);
            return;
        }

        if (!string.Equals(comms.ConnectionIdentifier, _connectionId.ToString(), StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "[{ClientId}] Dropping delivery for connection {Delivered}, ours is {Ours}",
                _clientIdentifier, comms.ConnectionIdentifier, _connectionId);
            return;
        }

        await SendRaw(comms.Payload.ToByteArray());
    }
    #endregion

    #region Disposal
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

            if (_clientIdentifier is not null && _subscribed)
            {
                _subscription.Unsubscribe(_clientIdentifier, _connectionId);
                await PublishClientDisconnect();
            }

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

    private async Task PublishClientDisconnect()
    {
        if (_ingressChannelName is null)
        {
            return;
        }

        try
        {
            await PublishComms(CommsMessageType.ClientDisconnect, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientId}] Failed to publish ClientDisconnect", _clientIdentifier);
        }
    }
    #endregion

    public async Task Consume(WebSocket webSocket, string clientIdentifier)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WebSocketDigestionService));
        }

        _webSocket = webSocket ?? throw new ArgumentNullException(nameof(webSocket));
        _clientIdentifier = clientIdentifier ?? throw new ArgumentNullException(nameof(clientIdentifier));
        _connectedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Keep reading the legacy Comms:RequestQueue key so deployed config keeps working.
        _ingressChannelName = _config.GetSection("Comms")["RequestQueue"]
            ?? throw new InvalidOperationException("'RequestQueue' configuration is not set.");

        _subscription.Subscribe(_clientIdentifier, _connectionId, (response, _) => OnComms(response.Payload));
        _subscribed = true;

        // Tell Core only after the subscription exists, so a queued
        // outbound CALL dispatched on connect can be delivered to this socket.
        await PublishComms(CommsMessageType.ClientConnect, null);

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
                    await PublishComms(CommsMessageType.OcppFrame, received);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[{ClientId}] Error forwarding frame — dropping.", clientIdentifier);
                }
            }
        }

        await _cts.CancelAsync();
        _subscription.Unsubscribe(_clientIdentifier, _connectionId);
    }
}
