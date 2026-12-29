using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Medinilla.Simulator.Tests.Framing;

internal sealed record IncomingCall(string MessageId, string Action, JsonElement Frame);

internal sealed class OcppWebSocketClient : IAsyncDisposable
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);

    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _loopCts = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentQueue<JsonElement> _receivedFrames = new();
    private readonly TaskCompletionSource<(WebSocketCloseStatus? Status, string? Description)> _closed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<IncomingCall, Task<string?>> _onCall;
    private Task? _receiveLoop;
    private int _disposed;

    public OcppWebSocketClient(Func<IncomingCall, Task<string?>> onCall)
    {
        _onCall = onCall;
    }

    public string? SubProtocol => _socket.SubProtocol;

    public IReadOnlyList<JsonElement> ReceivedFrames => _receivedFrames.ToArray();

    public Task ConnectAsync(Uri uri, string? subProtocol, CancellationToken ct = default) =>
        ConnectAsync(uri, subProtocol, authorization: null, ct);

    public async Task ConnectAsync(
        Uri uri,
        string? subProtocol,
        string? authorization,
        CancellationToken ct = default)
    {
        if (subProtocol is not null)
        {
            _socket.Options.AddSubProtocol(subProtocol);
        }

        if (authorization is not null)
        {
            _socket.Options.SetRequestHeader("Authorization", authorization);
        }

        await _socket.ConnectAsync(uri, ct);
    }

    public static string CreateBasicAuthorization(string identity, string password) =>
        CreateBasicAuthorization(identity, Encoding.UTF8.GetBytes(password));

    public static string CreateBasicAuthorization(string identity, byte[] password)
    {
        var prefix = Encoding.UTF8.GetBytes(identity + ":");
        var bytes = new byte[prefix.Length + password.Length];
        prefix.CopyTo(bytes, 0);
        password.CopyTo(bytes, prefix.Length);
        return "Basic " + Convert.ToBase64String(bytes);
    }

    public Task<(WebSocketCloseStatus? Status, string? Description)> WaitForCloseAsync(
        CancellationToken ct = default) => _closed.Task.WaitAsync(ct);

    public Task SendRawFrameAsync(string frame, CancellationToken ct = default) =>
        SendTextAsync(frame, ct);

    public void StartReceiving()
    {
        _receiveLoop = Task.Run(ReceiveLoopAsync);
    }

    public Task<JsonElement> SendCallAsync(string action, string payloadJson, CancellationToken ct = default)
    {
        var messageId = Guid.NewGuid().ToString("N");
        return SendRawCallAsync(messageId, action, payloadJson, ct);
    }

    public async Task<JsonElement> SendRawCallAsync(
        string messageId,
        string action,
        string? payloadJson,
        CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(messageId, tcs))
        {
            throw new InvalidOperationException($"Message ID {messageId} is already awaiting a reply.");
        }

        try
        {
            await SendTextAsync(BuildCallFrame(messageId, action, payloadJson), ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ReplyTimeout);
            return await tcs.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out waiting for a reply to message {messageId}.");
        }
        finally
        {
            _pending.TryRemove(messageId, out _);
        }
    }

    public async Task CloseAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Charger closing", timeout.Token);
            }
            catch (Exception)
            {
            }
        }

        _socket.Abort();
        await StopReceivingAsync();
    }

    public void Drop()
    {
        _socket.Abort();
        _loopCts.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _socket.Abort();
        await _loopCts.CancelAsync();
        await StopReceivingAsync();
        _socket.Dispose();
        _loopCts.Dispose();
        _sendLock.Dispose();
    }

    private async Task StopReceivingAsync()
    {
        var receiveLoop = _receiveLoop;
        if (receiveLoop is null)
        {
            return;
        }

        try
        {
            await receiveLoop;
        }
        catch (Exception)
        {
        }
    }

    private static string BuildCallFrame(string messageId, string action, string? payloadJson)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(2);
            writer.WriteStringValue(messageId);
            writer.WriteStringValue(action);
            if (payloadJson is not null)
            {
                writer.WriteRawValue(payloadJson);
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string BuildResultFrame(string messageId, string payloadJson)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(3);
            writer.WriteStringValue(messageId);
            writer.WriteRawValue(payloadJson);
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private async Task SendTextAsync(string frame, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(frame);
        await _sendLock.WaitAsync(ct);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            var buffer = new byte[4096];
            while (!_loopCts.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _loopCts.Token);
                    if (result.CloseStatus.HasValue)
                    {
                        _closed.TrySetResult((result.CloseStatus, result.CloseStatusDescription));
                        await AcknowledgeCloseAsync(result);
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _closed.TrySetResult((_socket.CloseStatus, _socket.CloseStatusDescription));
                    return;
                }

                var frame = Encoding.UTF8.GetString(message.ToArray());
                await DispatchFrameAsync(frame);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            _closed.TrySetResult((_socket.CloseStatus, _socket.CloseStatusDescription));
            var closed = new WebSocketException("The OCPP connection was closed.");
            foreach (var pending in _pending)
            {
                pending.Value.TrySetException(closed);
            }
        }
    }

    private async Task AcknowledgeCloseAsync(WebSocketReceiveResult result)
    {
        try
        {
            if (_socket.State == WebSocketState.CloseReceived)
            {
                await _socket.CloseOutputAsync(
                    result.CloseStatus ?? WebSocketCloseStatus.NormalClosure,
                    result.CloseStatusDescription,
                    CancellationToken.None);
            }
        }
        catch (Exception)
        {
        }
    }

    private async Task DispatchFrameAsync(string frame)
    {
        using var document = JsonDocument.Parse(frame);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2)
        {
            return;
        }

        _receivedFrames.Enqueue(root.Clone());
        var messageType = root[0].GetInt32();
        var messageId = root[1].GetString()!;

        if (messageType == 2)
        {
            var action = root[2].GetString()!;
            var incoming = new IncomingCall(messageId, action, root.Clone());
            var responsePayload = await _onCall(incoming);
            if (responsePayload is not null)
            {
                await SendTextAsync(BuildResultFrame(messageId, responsePayload), _loopCts.Token);
            }
            return;
        }

        if (messageType is 3 or 4 && _pending.TryGetValue(messageId, out var pending))
        {
            pending.TrySetResult(root.Clone());
        }
    }
}
