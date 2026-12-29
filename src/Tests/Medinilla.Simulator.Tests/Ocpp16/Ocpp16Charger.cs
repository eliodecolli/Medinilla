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

    public Task<JsonElement> AuthorizeAsync(string idTag, CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["idTag"] = idTag,
        };
        return _connection.SendCallAsync("Authorize", JsonSerializer.Serialize(payload), ct);
    }

    public Task<JsonElement> StartTransactionAsync(
        int connectorId,
        string idTag,
        decimal meterStart,
        DateTime timestamp,
        CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["connectorId"] = connectorId,
            ["idTag"] = idTag,
            ["meterStart"] = meterStart,
            ["timestamp"] = FormatTimestamp(timestamp),
        };
        return _connection.SendCallAsync("StartTransaction", JsonSerializer.Serialize(payload), ct);
    }

    public Task<JsonElement> StopTransactionAsync(
        int transactionId,
        decimal meterStop,
        DateTime timestamp,
        string? idTag = null,
        string? reason = null,
        IReadOnlyList<(DateTime Timestamp, string Value)>? transactionData = null,
        CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["transactionId"] = transactionId,
            ["meterStop"] = meterStop,
            ["timestamp"] = FormatTimestamp(timestamp),
        };
        if (idTag is not null)
        {
            payload["idTag"] = idTag;
        }

        if (reason is not null)
        {
            payload["reason"] = reason;
        }

        if (transactionData is not null)
        {
            payload["transactionData"] = transactionData
                .Select(reading => new Dictionary<string, object?>
                {
                    ["timestamp"] = FormatTimestamp(reading.Timestamp),
                    ["sampledValue"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["value"] = reading.Value,
                        },
                    },
                })
                .ToArray();
        }

        return _connection.SendCallAsync("StopTransaction", JsonSerializer.Serialize(payload), ct);
    }

    public Task<JsonElement> MeterValuesAsync(
        int connectorId,
        int? transactionId,
        DateTime timestamp,
        string value,
        string? measurand = null,
        string? unit = null,
        CancellationToken ct = default)
    {
        var sampledValue = new Dictionary<string, object?>
        {
            ["value"] = value,
        };
        if (measurand is not null)
        {
            sampledValue["measurand"] = measurand;
        }

        if (unit is not null)
        {
            sampledValue["unit"] = unit;
        }

        var payload = new Dictionary<string, object?>
        {
            ["connectorId"] = connectorId,
            ["meterValue"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["timestamp"] = FormatTimestamp(timestamp),
                    ["sampledValue"] = new[] { sampledValue },
                },
            },
        };
        if (transactionId.HasValue)
        {
            payload["transactionId"] = transactionId.Value;
        }

        return _connection.SendCallAsync("MeterValues", JsonSerializer.Serialize(payload), ct);
    }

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
