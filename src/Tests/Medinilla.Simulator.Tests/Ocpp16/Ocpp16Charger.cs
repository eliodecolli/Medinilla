using System.Globalization;
using System.Text.Json;
using Medinilla.Simulator.Tests.Fixture;
using Medinilla.Simulator.Tests.Framing;

namespace Medinilla.Simulator.Tests.Ocpp16;

internal sealed class Ocpp16Charger : IAsyncDisposable
{
    public const string SubProtocol = "ocpp1.6";

    private readonly OcppWebSocketClient _connection;

    private Ocpp16Charger(OcppWebSocketClient connection)
    {
        _connection = connection;
    }

    public IReadOnlyList<JsonElement> ReceivedFrames => _connection.ReceivedFrames;

    public static async Task<Ocpp16Charger> ConnectAsync(
        SimulatorHost host,
        string chargerId,
        string? password,
        CancellationToken ct = default)
    {
        var authorization = password is null
            ? null
            : OcppWebSocketClient.CreateBasicAuthorization(chargerId, password);
        var connection = new OcppWebSocketClient(_ => Task.FromResult("{}"));
        await connection.ConnectAsync(host.WebSocketUri(chargerId), SubProtocol, authorization, ct);
        var charger = new Ocpp16Charger(connection);
        connection.StartReceiving();
        return charger;
    }

    public Task<JsonElement> BootAsync(CancellationToken ct = default) =>
        _connection.SendCallAsync(
            "BootNotification",
            """{"chargePointVendor":"SimVendor","chargePointModel":"SimModel","chargePointSerialNumber":"SN-1","firmwareVersion":"1.0"}""",
            ct);

    public Task<JsonElement> HeartbeatAsync(CancellationToken ct = default) =>
        _connection.SendCallAsync("Heartbeat", "{}", ct);

    public Task<JsonElement> StatusNotificationAsync(
        int connectorId,
        string status,
        DateTime? timestamp = null,
        string errorCode = "NoError",
        CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["connectorId"] = connectorId,
            ["errorCode"] = errorCode,
            ["status"] = status,
        };
        if (timestamp.HasValue)
        {
            payload["timestamp"] = FormatTimestamp(timestamp.Value);
        }

        return _connection.SendCallAsync("StatusNotification", JsonSerializer.Serialize(payload), ct);
    }

    public Task<JsonElement> DataTransferAsync(
        string vendorId,
        string? messageId = null,
        string? data = null,
        CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["vendorId"] = vendorId,
        };
        if (messageId is not null)
        {
            payload["messageId"] = messageId;
        }

        if (data is not null)
        {
            payload["data"] = data;
        }

        return _connection.SendCallAsync("DataTransfer", JsonSerializer.Serialize(payload), ct);
    }

    public Task<JsonElement> SendCallAsync(string action, string payloadJson, CancellationToken ct = default) =>
        _connection.SendCallAsync(action, payloadJson, ct);

    public Task SendRawFrameAsync(string frame, CancellationToken ct = default) =>
        _connection.SendRawFrameAsync(frame, ct);

    public void Drop() => _connection.Drop();

    public Task<(System.Net.WebSockets.WebSocketCloseStatus? Status, string? Description)> WaitForCloseAsync(
        CancellationToken ct = default) => _connection.WaitForCloseAsync(ct);

    public Task CloseAsync() => _connection.CloseAsync();

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private static string FormatTimestamp(DateTime timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
