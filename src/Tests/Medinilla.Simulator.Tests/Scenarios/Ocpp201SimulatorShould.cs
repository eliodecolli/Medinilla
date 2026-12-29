using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Medinilla.Adapters.Grpc.Contracts;
using Medinilla.Adapters.Grpc.Contracts.Provisioning;
using Medinilla.Adapters.Grpc.Contracts.Query;
using Medinilla.Adapters.Grpc.Contracts.Service;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Simulator.Tests.Fixture;
using Medinilla.Simulator.Tests.Framing;
using Medinilla.Simulator.Tests.Ocpp201;

namespace Medinilla.Simulator.Tests.Scenarios;

public class Ocpp201SimulatorShould : IAsyncLifetime
{
    private const string ChargerId = "station-1";
    private const string Password = "0123456789abcdef";
    private const string NewPassword = "fedcba9876543210";

    private SimulatorHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await SimulatorHost.StartAsync();
        await _host.ProvisionChargerAsync(ChargerId, Password);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task AcceptBootAndReturnUtcTimeOnHeartbeat()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);

        var boot = await charger.BootAsync();

        Assert.Equal(3, boot[0].GetInt32());
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());

        var before = DateTime.UtcNow;
        var heartbeat = await charger.HeartbeatAsync();

        Assert.Equal(3, heartbeat[0].GetInt32());
        var currentTimeText = heartbeat[2].GetProperty("currentTime").GetString()!;
        Assert.EndsWith("Z", currentTimeText);
        var currentTime = DateTime.Parse(
            currentTimeText,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
        Assert.Equal(DateTimeKind.Utc, currentTime.Kind);
        Assert.InRange(currentTime, before.AddSeconds(-5), DateTime.UtcNow.AddSeconds(5));
    }

    [Fact]
    public async Task RefuseACallBeforeTheFirstBootWithSecurityError()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);

        var reply = await charger.HeartbeatAsync();

        Assert.Equal(4, reply[0].GetInt32());
        Assert.Equal("SecurityError", reply[2].GetString());
    }

    [Fact]
    public async Task KeepRegistrationAcrossReconnectAndReportConnectionState()
    {
        var first = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        var boot = await first.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());

        first.Drop();
        await BoundedWait.UntilAsync(
            async () => !(await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as disconnected");

        var disconnected = await GetChargerAsync(ChargerId);
        Assert.False(disconnected.Connected);
        Assert.Equal("Accepted", disconnected.RegistrationStatus);

        await using var second = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await BoundedWait.UntilAsync(
            async () => (await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as reconnected");

        var connected = await GetChargerAsync(ChargerId);
        Assert.True(connected.Connected);
        Assert.Equal("Accepted", connected.RegistrationStatus);

        var heartbeat = await second.HeartbeatAsync();
        Assert.Equal(3, heartbeat[0].GetInt32());
        Assert.True(heartbeat[2].TryGetProperty("currentTime", out _));
    }

    [Fact]
    public async Task AuthorizeTheDefaultTokenCaseInsensitivelyAndReportUnknownTokens()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var accepted = await charger.AuthorizeAsync("deadbeef");
        Assert.Equal(3, accepted[0].GetInt32());
        Assert.Equal("Accepted", accepted[2].GetProperty("idTokenInfo").GetProperty("status").GetString());

        var unknown = await charger.AuthorizeAsync("NOT-A-TOKEN");
        Assert.Equal(3, unknown[0].GetInt32());
        Assert.Equal("Unknown", unknown[2].GetProperty("idTokenInfo").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ExposeStatusNotificationsThroughGetChargerAndWebhooks()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        var timestamp = DateTime.UtcNow;

        var reply = await charger.StatusNotificationAsync(2, 1, "Occupied", timestamp);

        Assert.Equal(3, reply[0].GetInt32());
        var chargerRead = await GetChargerAsync(ChargerId);
        var connector = Assert.Single(chargerRead.Connectors);
        Assert.Equal(2, connector.EvseId);
        Assert.Equal(1, connector.ConnectorId);
        Assert.Equal("Occupied", connector.ConnectorStatus);

        var webhook = await WaitForWebhookAsync(
            "connector.status",
            e => StatusNotificationEvent.Parser.ParseFrom(e.EventData).ChargerId == ChargerId);
        var statusEvent = StatusNotificationEvent.Parser.ParseFrom(webhook.EventData);
        Assert.Equal(ChargerId, statusEvent.ChargerId);
        Assert.Equal(2, statusEvent.EvseId);
        Assert.Equal(1, statusEvent.ConnectorId);
        Assert.Equal("Occupied", statusEvent.ConnectorStatus);
        Assert.Equal(timestamp, statusEvent.Timestamp.ToDateTime());
    }

    [Fact]
    public async Task RunAFullTransactionAndEmitLifecycleWebhooksWithConsumption()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        var startedAt = DateTime.UtcNow.AddMinutes(-2);
        var updatedAt = DateTime.UtcNow.AddMinutes(-1);
        var endedAt = DateTime.UtcNow;

        Assert.Equal(3, (await charger.StartTransactionAsync("tx-full", "deadbeef", 1000m, startedAt, 0))[0].GetInt32());
        Assert.Equal(3, (await charger.UpdateTransactionAsync("tx-full", 1250m, updatedAt, 1))[0].GetInt32());
        Assert.Equal(3, (await charger.EndTransactionAsync("tx-full", 1500m, endedAt, 2))[0].GetInt32());

        var startedWebhook = await WaitForWebhookAsync(
            "transaction.started",
            e => TransactionLifecycleEvent.Parser.ParseFrom(e.EventData).TransactionId == "tx-full");
        var endedWebhook = await WaitForWebhookAsync(
            "transaction.ended",
            e => TransactionLifecycleEvent.Parser.ParseFrom(e.EventData).TransactionId == "tx-full");

        var startedEvent = TransactionLifecycleEvent.Parser.ParseFrom(startedWebhook.EventData);
        var endedEvent = TransactionLifecycleEvent.Parser.ParseFrom(endedWebhook.EventData);
        Assert.Equal(ChargerId, startedEvent.ChargerId);
        Assert.Equal("tx-full", startedEvent.TransactionId);
        Assert.False(startedEvent.HasConsumptionWh);
        Assert.Equal(ChargerId, endedEvent.ChargerId);
        Assert.Equal("tx-full", endedEvent.TransactionId);
        Assert.True(endedEvent.HasConsumptionWh);
        Assert.Equal(500d, endedEvent.ConsumptionWh);
    }

    [Fact]
    public async Task AnswerEndedWithUnknownTokenAndEmitEndedWebhook()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var reply = await charger.EndTransactionAsync(
            "tx-unknown-token",
            100m,
            DateTime.UtcNow,
            0,
            token: "unknown-token");

        Assert.Equal(3, reply[0].GetInt32());
        var webhook = await WaitForWebhookAsync(
            "transaction.ended",
            e => TransactionLifecycleEvent.Parser.ParseFrom(e.EventData).TransactionId == "tx-unknown-token");
        var endedEvent = TransactionLifecycleEvent.Parser.ParseFrom(webhook.EventData);
        Assert.Equal(ChargerId, endedEvent.ChargerId);
        Assert.Equal("tx-unknown-token", endedEvent.TransactionId);
    }

    [Fact]
    public async Task ForwardRemoteStartWithAShortTokenAndRecordTheChargerReply()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        var authorizationUserId = await _host.GetAuthorizationUserIdAsync(ChargerId);

        var response = await _host.OcppClient.RequestStartTransactionAsync(new RequestStartTransactionRequest
        {
            ClientIdentifier = ChargerId,
            AuthorizationUserId = authorizationUserId.ToString("D"),
            DurationSeconds = 3600,
            RemoteStartId = 42,
            EvseId = 1,
        });

        Assert.False(response.Error.HasError);
        Assert.Equal("Central", response.Token.Type);
        Assert.InRange(response.Token.Token.Length, 1, 36);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));

        var call = await charger.WaitForCallAsync("RequestStartTransaction");
        Assert.Equal(response.CorrelationId, call[1].GetString());
        var payload = call[3];
        Assert.Equal(response.Token.Token, payload.GetProperty("idToken").GetProperty("idToken").GetString());
        Assert.Equal("Central", payload.GetProperty("idToken").GetProperty("type").GetString());
        Assert.Equal(42, payload.GetProperty("remoteStartId").GetInt32());
        Assert.Equal(1, payload.GetProperty("evseId").GetInt32());

        await BoundedWait.UntilAsync(async () =>
        {
            var executed = await _host.OcppClient.FetchExecutedCommandsAsync(new FetchExecutedCommandsRequest
            {
                ClientIdentifier = ChargerId,
            });
            return executed.Executions.Any(e =>
                e.ActionName == "RequestStartTransaction" && e.ErrorMessage == "Accepted");
        }, "FetchExecutedCommands to record the charger's remote start reply");

        var fetched = await _host.OcppClient.FetchExecutedCommandsAsync(new FetchExecutedCommandsRequest
        {
            ClientIdentifier = ChargerId,
        });
        var execution = Assert.Single(fetched.Executions, e => e.ActionName == "RequestStartTransaction");
        Assert.Equal(ChargerId, execution.ClientIdentifier);
        Assert.False(execution.Error);
        Assert.Equal("Accepted", execution.ErrorMessage);
    }

    [Fact]
    public async Task ForwardRemoteStopAndResetCommands()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var stopResponse = await _host.OcppClient.RequestStopTransactionAsync(new RequestStopTransactionRequest
        {
            ClientIdentifier = ChargerId,
            TransactionId = "tx-stop",
        });
        Assert.False(stopResponse.Error.HasError);
        var stopCall = await charger.WaitForCallAsync("RequestStopTransaction");
        Assert.Equal("tx-stop", stopCall[3].GetProperty("transactionId").GetString());

        var resetResponse = await _host.OcppClient.ResetAsync(new ResetRequest
        {
            ClientIdentifier = ChargerId,
            Type = ResetType.Graceful,
        });
        Assert.False(resetResponse.Error.HasError);
        var resetCall = await charger.WaitForCallAsync("Reset");
        Assert.Equal("Immediate", resetCall[3].GetProperty("type").GetString());
    }

    [Fact]
    public async Task ReportNotConnectedForACommandToAnOfflineCharger()
    {
        var response = await _host.OcppClient.RequestStopTransactionAsync(new RequestStopTransactionRequest
        {
            ClientIdentifier = "offline-charger",
            TransactionId = "tx-offline",
        });

        Assert.True(response.Error.HasError);
        using var error = JsonDocument.Parse(response.Error.Message);
        Assert.Equal(4, error.RootElement[0].GetInt32());
        Assert.Equal("GenericError", error.RootElement[2].GetString());
        Assert.StartsWith("NotConnected", error.RootElement[3].GetString());
    }

    [Fact]
    public async Task RejectInvalidCallsWithFormatViolationAndUnknownActionsWithNotImplemented()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);

        var invalid = await charger.SendCallWithoutPayloadAsync();
        Assert.Equal(4, invalid[0].GetInt32());
        Assert.Equal("invalid-call", invalid[1].GetString());
        Assert.Equal("FormatViolation", invalid[2].GetString());

        var unknown = await charger.SendCallAsync("MysteryAction", "{}");
        Assert.Equal(4, unknown[0].GetInt32());
        Assert.Equal("NotImplemented", unknown[2].GetString());
    }

    [Fact]
    public async Task ReturnNotFoundForAnUnknownCharger()
    {
        await AssertConnectionRejectedAsync("unknown-charger", Password, "404");
    }

    [Fact]
    public async Task RejectAWrongPasswordWithUnauthorized()
    {
        await AssertConnectionRejectedAsync(ChargerId, "wrong-password-123", "401");
    }

    [Fact]
    public async Task CloseTheLiveConnectionWhenThePasswordChanges()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        var boot = await charger.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());

        var changed = await _host.ProvisioningClient.SetChargerPasswordAsync(new SetChargerPasswordRequest
        {
            ClientIdentifier = ChargerId,
            PasswordText = NewPassword,
        });

        Assert.Equal(2, changed.Version);
        Assert.True(changed.Propagated);
        var close = await charger.WaitForCloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WebSocketCloseStatus.NormalClosure, close.Status);
        Assert.Equal("Credential changed", close.Description);
        await AssertConnectionRejectedAsync(ChargerId, Password, "401");

        await using var reconnected = await Ocpp201Charger.ConnectAsync(_host, ChargerId, NewPassword);
        var reconnectedBoot = await reconnected.BootAsync();
        Assert.Equal("Accepted", reconnectedBoot[2].GetProperty("status").GetString());
    }

    [Fact]
    public async Task CloseTheLiveConnectionWhenTheCredentialIsRevoked()
    {
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        var boot = await charger.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());

        var revoked = await _host.ProvisioningClient.RevokeChargerCredentialAsync(new RevokeChargerCredentialRequest
        {
            ClientIdentifier = ChargerId,
        });

        Assert.Equal(2, revoked.Version);
        Assert.True(revoked.Propagated);
        var close = await charger.WaitForCloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WebSocketCloseStatus.NormalClosure, close.Status);
        Assert.Equal("Credential revoked", close.Description);
        await AssertConnectionRejectedAsync(ChargerId, Password, "401");
    }

    private async Task AssertConnectionRejectedAsync(string chargerId, string password, string statusCode)
    {
        await using var connection = new OcppWebSocketClient(_ => Task.FromResult<string?>("{}"));
        var exception = await Assert.ThrowsAsync<WebSocketException>(() => connection.ConnectAsync(
            _host.WebSocketUri(chargerId),
            Ocpp201Charger.SubProtocol,
            OcppWebSocketClient.CreateBasicAuthorization(chargerId, password)));
        Assert.Contains(statusCode, exception.Message);
    }

    private async Task<Charger> GetChargerAsync(string chargerId)
    {
        var response = await _host.QueryClient.GetChargerAsync(new GetChargerRequest
        {
            ClientIdentifier = chargerId,
        });
        return response.Charger;
    }

    private async Task<MedinillaHttpEvent> WaitForWebhookAsync(
        string eventType,
        Func<MedinillaHttpEvent, bool> predicate)
    {
        MedinillaHttpEvent? match = null;
        await BoundedWait.UntilAsync(
            () =>
            {
                match = _host.Webhooks.Events
                    .Select(captured => captured.Event)
                    .FirstOrDefault(e => e.EventType == eventType && predicate(e));
                return match is not null;
            },
            $"webhook {eventType}");
        return match!;
    }
}
