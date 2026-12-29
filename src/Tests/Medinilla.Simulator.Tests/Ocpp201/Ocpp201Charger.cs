using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Medinilla.Simulator.Tests.Fixture;
using Medinilla.Simulator.Tests.Framing;

namespace Medinilla.Simulator.Tests.Ocpp201;

internal sealed class Ocpp201Charger : IAsyncDisposable
{
    public const string SubProtocol = "ocpp2.0.1";

    private readonly OcppWebSocketClient _connection;
    private readonly ConcurrentQueue<JsonElement> _receivedCalls = new();

    private Ocpp201Charger(OcppWebSocketClient connection)
    {
        _connection = connection;
    }

    public static async Task<Ocpp201Charger> ConnectAsync(
        SimulatorHost host,
        string chargerId,
        string? password,
        CancellationToken ct = default)
    {
        var authorization = password is null
            ? null
            : OcppWebSocketClient.CreateBasicAuthorization(chargerId, password);
        Ocpp201Charger? charger = null;
        var connection = new OcppWebSocketClient(call => Task.FromResult<string?>(charger!.AnswerCall(call)));
        await connection.ConnectAsync(host.WebSocketUri(chargerId), SubProtocol, authorization, ct);
        charger = new Ocpp201Charger(connection);
        connection.StartReceiving();
        return charger;
    }

    public IReadOnlyList<JsonElement> ReceivedFrames => _connection.ReceivedFrames;

    public Task<JsonElement> BootAsync(CancellationToken ct = default) =>
        _connection.SendCallAsync(
            "BootNotification",
            """{"reason":"PowerUp","chargingStation":{"model":"SimModel","vendorName":"SimVendor","serialNumber":"SN-1","firmwareVersion":"1.0"}}""",
            ct);

    public Task<JsonElement> HeartbeatAsync(CancellationToken ct = default) =>
        _connection.SendCallAsync("Heartbeat", "{}", ct);

    public Task<JsonElement> AuthorizeAsync(
        string token,
        string type = "ISO14443",
        CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["idToken"] = new Dictionary<string, object?>
            {
                ["idToken"] = token,
                ["type"] = type,
            },
        });
        return _connection.SendCallAsync("Authorize", payload, ct);
    }

    public Task<JsonElement> StatusNotificationAsync(
        int evseId,
        int connectorId,
        string status,
        DateTime timestamp,
        CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["timestamp"] = FormatTimestamp(timestamp),
            ["connectorStatus"] = status,
            ["evseId"] = evseId,
            ["connectorId"] = connectorId,
        });
        return _connection.SendCallAsync("StatusNotification", payload, ct);
    }

    public Task<JsonElement> StartTransactionAsync(
        string transactionId,
        string token,
        decimal meterStart,
        DateTime timestamp,
        int seqNo = 0,
        CancellationToken ct = default) =>
        SendTransactionEventAsync(
            "Started",
            "Authorized",
            seqNo,
            transactionId,
            timestamp,
            token,
            "Transaction.Begin",
            meterStart,
            chargingState: "Charging",
            stoppedReason: null,
            ct);

    public Task<JsonElement> UpdateTransactionAsync(
        string transactionId,
        decimal meter,
        DateTime timestamp,
        int seqNo,
        CancellationToken ct = default) =>
        SendTransactionEventAsync(
            "Updated",
            "MeterValuePeriodic",
            seqNo,
            transactionId,
            timestamp,
            token: null,
            "Sample.Periodic",
            meter,
            chargingState: null,
            stoppedReason: null,
            ct);

    public Task<JsonElement> EndTransactionAsync(
        string transactionId,
        decimal meterEnd,
        DateTime timestamp,
        int seqNo,
        string? token = null,
        CancellationToken ct = default) =>
        SendTransactionEventAsync(
            "Ended",
            "RemoteStop",
            seqNo,
            transactionId,
            timestamp,
            token,
            "Transaction.End",
            meterEnd,
            chargingState: null,
            stoppedReason: "Remote",
            ct);

    public Task<JsonElement> SendCallAsync(string action, string payloadJson, CancellationToken ct = default) =>
        _connection.SendCallAsync(action, payloadJson, ct);

    public Task<JsonElement> SendCallWithoutPayloadAsync(CancellationToken ct = default) =>
        _connection.SendRawCallAsync("invalid-call", "Heartbeat", payloadJson: null, ct);

    public async Task<JsonElement> WaitForCallAsync(
        string action,
        Func<JsonElement, bool>? predicate = null,
        TimeSpan? timeout = null)
    {
        JsonElement? match = null;
        await BoundedWait.UntilAsync(() =>
        {
            foreach (var call in _receivedCalls)
            {
                if (call[2].GetString() != action)
                {
                    continue;
                }

                if (predicate is not null && !predicate(call))
                {
                    continue;
                }

                match = call;
                return true;
            }

            return false;
        }, $"charger to receive {action}", timeout);

        return match!.Value;
    }

    public void Drop() => _connection.Drop();

    public Task<(System.Net.WebSockets.WebSocketCloseStatus? Status, string? Description)> WaitForCloseAsync(
        CancellationToken ct = default) => _connection.WaitForCloseAsync(ct);

    public Task CloseAsync() => _connection.CloseAsync();

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private string AnswerCall(IncomingCall call)
    {
        _receivedCalls.Enqueue(call.Frame);
        return call.Action switch
        {
            "RequestStartTransaction" => """{"status":"Accepted","transactionId":"tx-remote-1"}""",
            "RequestStopTransaction" => """{"status":"Accepted"}""",
            "Reset" => """{"status":"Accepted"}""",
            _ => "{}",
        };
    }

    private Task<JsonElement> SendTransactionEventAsync(
        string eventType,
        string triggerReason,
        int seqNo,
        string transactionId,
        DateTime timestamp,
        string? token,
        string? meterContext,
        decimal? meterValue,
        string? chargingState,
        string? stoppedReason,
        CancellationToken ct)
    {
        var transactionInfo = new Dictionary<string, object?>
        {
            ["transactionId"] = transactionId,
        };
        if (chargingState is not null)
        {
            transactionInfo["chargingState"] = chargingState;
        }

        if (stoppedReason is not null)
        {
            transactionInfo["stoppedReason"] = stoppedReason;
        }

        var payload = new Dictionary<string, object?>
        {
            ["eventType"] = eventType,
            ["timestamp"] = FormatTimestamp(timestamp),
            ["triggerReason"] = triggerReason,
            ["seqNo"] = seqNo,
            ["transactionInfo"] = transactionInfo,
            ["evse"] = new Dictionary<string, object?>
            {
                ["id"] = 1,
                ["connectorId"] = 1,
            },
        };

        if (token is not null)
        {
            payload["idToken"] = new Dictionary<string, object?>
            {
                ["idToken"] = token,
                ["type"] = "ISO14443",
            };
        }

        if (meterContext is not null && meterValue.HasValue)
        {
            payload["meterValue"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["timestamp"] = FormatTimestamp(timestamp),
                    ["sampledValue"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["value"] = meterValue.Value,
                            ["context"] = meterContext,
                        },
                    },
                },
            };
        }

        return _connection.SendCallAsync("TransactionEvent", JsonSerializer.Serialize(payload), ct);
    }

    private static string FormatTimestamp(DateTime timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
