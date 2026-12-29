using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging;
using Moq;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace Medinilla.Gateway.Tests;

internal sealed class FakeChargerIngress : IChargerIngress
{
    private readonly object _gate = new();
    private readonly List<string> _events = new();
    private readonly List<ChargerSession> _connects = new();
    private readonly List<(ChargerSession Session, byte[] Frame)> _frames = new();
    private readonly List<ChargerSession> _disconnects = new();
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Func<ChargerSession, Task>? OnConnectAsync { get; set; }
    public Func<ChargerSession, Task>? OnDisconnectAsync { get; set; }
    public Func<ChargerSession, byte[], Task>? OnFrameAsync { get; set; }
    public bool ThrowOnFrame { get; set; }
    public Exception? DisconnectException { get; set; }

    public Task Connected => _connected.Task;

    public IReadOnlyList<string> Events
    {
        get { lock (_gate) return _events.ToList(); }
    }

    public IReadOnlyList<ChargerSession> Connects
    {
        get { lock (_gate) return _connects.ToList(); }
    }

    public IReadOnlyList<(ChargerSession Session, byte[] Frame)> Frames
    {
        get { lock (_gate) return _frames.ToList(); }
    }

    public IReadOnlyList<ChargerSession> Disconnects
    {
        get { lock (_gate) return _disconnects.ToList(); }
    }

    public async Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _events.Add("connect");
            _connects.Add(session);
        }

        if (OnConnectAsync is not null)
        {
            await OnConnectAsync(session);
        }

        _connected.TrySetResult();
    }

    public async Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _events.Add("frame");
            _frames.Add((session, frame));
        }

        if (OnFrameAsync is not null)
        {
            await OnFrameAsync(session, frame);
        }

        if (ThrowOnFrame)
        {
            throw new InvalidOperationException("frame failed");
        }
    }

    public async Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _events.Add("disconnect");
            _disconnects.Add(session);
        }

        if (OnDisconnectAsync is not null)
        {
            await OnDisconnectAsync(session);
        }

        if (DisconnectException is not null)
        {
            throw DisconnectException;
        }
    }
}

internal sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = utcNow;

    public override DateTimeOffset GetUtcNow() => UtcNow;
}

internal sealed class FakeMessageQueue : IOcppMessageQueue
{
    private readonly object _gate = new();
    private readonly List<byte[]> _fromCharger = new();
    private readonly List<byte[]> _fromCore = new();
    private int _sweepCalls;
    private int _closeCalls;

    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromHours(1);
    public Func<byte[], OcppQueueActions>? OnFromCharger { get; set; }
    public Func<byte[], OcppQueueActions>? OnFromCore { get; set; }
    public Func<OcppQueueActions>? OnSweep { get; set; }
    public Func<OcppQueueActions>? OnClose { get; set; }

    public IReadOnlyList<byte[]> FromChargerFrames
    {
        get { lock (_gate) return _fromCharger.ToList(); }
    }

    public IReadOnlyList<byte[]> FromCoreFrames
    {
        get { lock (_gate) return _fromCore.ToList(); }
    }

    public int SweepCalls
    {
        get { lock (_gate) return _sweepCalls; }
    }

    public int CloseCalls
    {
        get { lock (_gate) return _closeCalls; }
    }

    public OcppQueueActions FromCharger(byte[] frame)
    {
        lock (_gate) _fromCharger.Add(frame);
        return OnFromCharger?.Invoke(frame) ?? new OcppQueueActions([frame], []);
    }

    public OcppQueueActions FromCore(byte[] frame)
    {
        lock (_gate) _fromCore.Add(frame);
        return OnFromCore?.Invoke(frame) ?? new OcppQueueActions([], [frame]);
    }

    public OcppQueueActions Sweep()
    {
        lock (_gate) _sweepCalls++;
        return OnSweep?.Invoke() ?? OcppQueueActions.None;
    }

    public OcppQueueActions Close()
    {
        lock (_gate) _closeCalls++;
        return OnClose?.Invoke() ?? OcppQueueActions.None;
    }
}

// A websocket the test drives: Push() hands the service one complete message,
// PushFragments() splits one message across frames, PushClose() ends the socket.
internal sealed class OpenWebSocket
{
    private sealed record Inbound(byte[][] Fragments, bool Close);

    private readonly Channel<Inbound> _inbound = Channel.CreateUnbounded<Inbound>();
    private readonly ConcurrentQueue<(byte[] Data, WebSocketReceiveResult Result)> _frames = new();
    private volatile bool _closed;

    public Mock<WebSocket> Mock { get; }

    public OpenWebSocket()
    {
        Mock = new Mock<WebSocket>();
        Mock.Setup(ws => ws.State).Returns(WebSocketState.Open);
        Mock.Setup(ws => ws.CloseStatus).Returns(() => _closed ? WebSocketCloseStatus.NormalClosure : null);
        Mock.Setup(ws => ws.ReceiveAsync(
                It.IsAny<ArraySegment<byte>>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (ArraySegment<byte> buffer, CancellationToken ct) =>
            {
                if (!_frames.TryDequeue(out var frame))
                {
                    var inbound = await _inbound.Reader.ReadAsync(ct);
                    if (inbound.Close)
                    {
                        _closed = true;
                        frame = (Array.Empty<byte>(), new WebSocketReceiveResult(0,
                            WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, "done"));
                    }
                    else
                    {
                        for (var i = 0; i < inbound.Fragments.Length; i++)
                        {
                            var part = inbound.Fragments[i];
                            _frames.Enqueue((part, new WebSocketReceiveResult(
                                part.Length, WebSocketMessageType.Text, i == inbound.Fragments.Length - 1)));
                        }
                        _frames.TryDequeue(out frame);
                    }
                }

                if (frame.Result.CloseStatus.HasValue)
                {
                    return frame.Result;
                }

                frame.Data.CopyTo(buffer.Array!, buffer.Offset);
                return frame.Result;
            });
        Mock.Setup(ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    public void Push(byte[] data) => _inbound.Writer.TryWrite(new Inbound([data], false));

    public void PushFragments(params byte[][] fragments) =>
        _inbound.Writer.TryWrite(new Inbound(fragments, false));

    public void PushClose() => _inbound.Writer.TryWrite(new Inbound([], true));
}

internal static class TestWebSocket
{
    public static Mock<WebSocket> CreateClosingMock()
    {
        var wsMock = new Mock<WebSocket>();
        wsMock.Setup(ws => ws.State).Returns(WebSocketState.Open);
        wsMock.Setup(ws => ws.ReceiveAsync(
                It.IsAny<ArraySegment<byte>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true,
                WebSocketCloseStatus.NormalClosure, "done"));
        wsMock.Setup(ws => ws.CloseStatus).Returns(WebSocketCloseStatus.NormalClosure);
        wsMock.Setup(ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return wsMock;
    }

    public static ConcurrentQueue<byte[]> WireSendCapture(Mock<WebSocket> wsMock)
    {
        var sentToWs = new ConcurrentQueue<byte[]>();
        wsMock.Setup(ws => ws.SendAsync(
                It.IsAny<ArraySegment<byte>>(),
                WebSocketMessageType.Text,
                true,
                It.IsAny<CancellationToken>()))
            .Callback<ArraySegment<byte>, WebSocketMessageType, bool, CancellationToken>(
                (data, _, _, _) => sentToWs.Enqueue(data.ToArray()))
            .Returns(Task.CompletedTask);
        wsMock.Setup(ws => ws.CloseAsync(
                It.IsAny<WebSocketCloseStatus>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return sentToWs;
    }

    public static async Task UntilAsync(Func<bool> condition, string because, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }

        Assert.Fail($"Timed out waiting for {because}.");
    }
}

internal sealed class FakeChargerCredentialSource : IChargerCredentialSource
{
    private readonly object _gate = new();
    private readonly List<(string ChargerId, bool Refresh)> _calls = new();

    public Func<string, bool, ChargerCredentialLookupResult> Handler { get; set; } =
        (_, _) => ChargerCredentialLookupResult.Unavailable;

    public IReadOnlyList<(string ChargerId, bool Refresh)> Calls
    {
        get { lock (_gate) return _calls.ToList(); }
    }

    public Task<ChargerCredentialLookupResult> GetAsync(
        string chargerId,
        bool refresh,
        CancellationToken ct = default)
    {
        lock (_gate)
        {
            _calls.Add((chargerId, refresh));
        }

        return Task.FromResult(Handler(chargerId, refresh));
    }
}

internal sealed class ListLogger<T> : ILogger<T>
{
    private readonly object _gate = new();
    private readonly List<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get { lock (_gate) return _entries.ToList(); }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
