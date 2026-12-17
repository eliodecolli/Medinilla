using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using System.Text.Json;

namespace Medinilla.Sequencing.Tests;

internal sealed class SharedLog
{
    private readonly object _gate = new();
    private readonly List<string> _events = new();

    public IReadOnlyList<string> Events
    {
        get { lock (_gate) return _events.ToList(); }
    }

    public void Add(string entry)
    {
        lock (_gate) _events.Add(entry);
    }
}

public sealed class FakeChargerIngress : IChargerIngress
{
    private readonly object _gate = new();
    private readonly List<ChargerSession> _connects = new();
    private readonly List<(ChargerSession Session, string Frame)> _frames = new();
    private readonly List<ChargerSession> _disconnects = new();

    internal SharedLog? Log { get; set; }

    public Func<ChargerSession, byte[], Task>? OnFrameAsync { get; set; }
    public Func<ChargerSession, Task>? OnConnectAsync { get; set; }
    public Func<ChargerSession, Task>? OnDisconnectAsync { get; set; }

    public IReadOnlyList<ChargerSession> Connects
    {
        get { lock (_gate) return _connects.ToList(); }
    }

    public IReadOnlyList<(ChargerSession Session, string Frame)> Frames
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
            _connects.Add(session);
            Log?.Add($"ingress.connect:{session.ChargerId}/{session.ConnectionId}");
        }

        if (OnConnectAsync is not null)
        {
            await OnConnectAsync(session);
        }
    }

    public async Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
    {
        var text = Encoding.UTF8.GetString(frame);

        lock (_gate)
        {
            _frames.Add((session, text));
            Log?.Add($"ingress.frame:{text}");
        }

        if (OnFrameAsync is not null)
        {
            await OnFrameAsync(session, frame);
        }
    }

    public async Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _disconnects.Add(session);
            Log?.Add($"ingress.disconnect:{session.ChargerId}/{session.ConnectionId}");
        }

        if (OnDisconnectAsync is not null)
        {
            await OnDisconnectAsync(session);
        }
    }
}

public sealed class FakeChargerConnections : IChargerConnections
{
    private readonly object _gate = new();
    private readonly List<(string ChargerId, string ConnectionId, string Frame)> _sends = new();

    internal SharedLog? Log { get; set; }

    public bool Result { get; set; } = true;

    public Func<string, string, byte[], Task<bool>>? OnSendAsync { get; set; }

    public IReadOnlyList<(string ChargerId, string ConnectionId, string Frame)> Sends
    {
        get { lock (_gate) return _sends.ToList(); }
    }

    public async Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
    {
        var text = Encoding.UTF8.GetString(frame);
        var result = OnSendAsync is not null
            ? await OnSendAsync(chargerId, connectionId, frame)
            : Result;

        lock (_gate)
        {
            _sends.Add((chargerId, connectionId, text));
            Log?.Add($"connections.send:{text}");
        }

        return result;
    }
}

internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan by) => _utcNow = _utcNow.Add(by);
}

internal static class TestFrames
{
    public static byte[] Call(string id, string action = "Action")
        => Encoding.UTF8.GetBytes($"[2,\"{id}\",\"{action}\",{{}}]");

    public static byte[] Result(string id)
        => Encoding.UTF8.GetBytes($"[3,\"{id}\",{{}}]");

    public static byte[] Error(string id)
        => Encoding.UTF8.GetBytes($"[4,\"{id}\",\"InternalError\",\"oops\",{{}}]");

    public static string CallText(string id, string action = "Action") => Encoding.UTF8.GetString(Call(id, action));

    public static string ResultText(string id) => Encoding.UTF8.GetString(Result(id));

    public static string ErrorText(string id) => Encoding.UTF8.GetString(Error(id));

    public static string ExpectedError(string id, string description)
        => Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(new object?[]
        {
            4,
            id,
            "GenericError",
            description,
            new Dictionary<string, object?>(),
        }));

    public static int MessageType(byte[] frame)
    {
        using var document = JsonDocument.Parse(frame);
        return document.RootElement[0].GetInt32();
    }

    public static string MessageId(byte[] frame)
    {
        using var document = JsonDocument.Parse(frame);
        return document.RootElement[1].GetString()!;
    }
}

internal sealed class SequencerHarness
{
    private readonly ServiceProvider _provider;

    public FakeChargerIngress Ingress { get; } = new();
    public FakeChargerConnections Connections { get; } = new();
    public SharedLog Log { get; } = new();
    public FakeTimeProvider Time { get; } = new();
    public OcppJSequencingOptions Options { get; }
    public ConnectionSequencer Sequencer { get; }

    public SequencerHarness(OcppJSequencingOptions? options = null)
    {
        Options = options ?? new OcppJSequencingOptions();
        Ingress.Log = Log;
        Connections.Log = Log;
        _provider = new ServiceCollection().BuildServiceProvider();
        Sequencer = new ConnectionSequencer(
            _provider,
            _provider.GetRequiredService<IServiceScopeFactory>(),
            ServiceDescriptor.Singleton<IChargerIngress>(Ingress),
            ServiceDescriptor.Singleton<IChargerConnections>(Connections),
            Options,
            Time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ConnectionSequencer>.Instance);
    }

    public static ChargerSession Session(string chargerId = "charger-1", string connectionId = "conn-1")
        => new(chargerId, connectionId, "ocpp2.0.1", 1);
}
