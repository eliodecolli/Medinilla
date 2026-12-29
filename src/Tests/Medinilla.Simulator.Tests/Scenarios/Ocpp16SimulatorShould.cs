using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Medinilla.Adapters.Grpc.Contracts.Provisioning;
using Medinilla.Adapters.Grpc.Contracts.Query;
using Medinilla.Adapters.Grpc.Contracts.Service;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Simulator.Tests.Fixture;
using Medinilla.Simulator.Tests.Framing;
using Medinilla.Simulator.Tests.Ocpp16;
using Medinilla.Simulator.Tests.Ocpp201;

namespace Medinilla.Simulator.Tests.Scenarios;

public class Ocpp16SimulatorShould : IAsyncLifetime
{
    private const string ChargerId = "station-16";
    private const string Password = "0123456789abcdef";
    private const string NewPassword = "fedcba9876543210";
    private static readonly DateTime StartTime = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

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
    public async Task RunBootHeartbeatStatusAndDataTransfer()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);

        var boot = await charger.BootAsync();
        Assert.Equal(3, boot[0].GetInt32());
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
        Assert.True(boot[2].GetProperty("interval").GetInt32() > 0);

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

        var connectorReply = await charger.StatusNotificationAsync(1, "Charging");
        Assert.Equal(3, connectorReply[0].GetInt32());
        var stationReply = await charger.StatusNotificationAsync(0, "Available");
        Assert.Equal(3, stationReply[0].GetInt32());

        var chargerRead = await GetChargerAsync(ChargerId);
        var connector = Assert.Single(chargerRead.Connectors);
        Assert.False(connector.HasEvseId);
        Assert.Equal(1, connector.ConnectorId);
        Assert.Equal("Charging", connector.ConnectorStatus);
        Assert.Equal("Available", chargerRead.Status);

        var dataTransfer = await charger.DataTransferAsync("acme", "m-1", "payload");
        Assert.Equal(3, dataTransfer[0].GetInt32());
        Assert.Equal("UnknownVendorId", dataTransfer[2].GetProperty("status").GetString());
        Assert.False(dataTransfer[2].TryGetProperty("data", out _));
    }

    [Fact]
    public async Task KeepRegistrationAcrossReconnectWithoutANewBoot()
    {
        await using var first = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        var boot = await first.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
        await BoundedWait.UntilAsync(async () =>
        {
            var charger = await GetChargerAsync(ChargerId);
            return charger.Connected && charger.Protocol == Ocpp16Charger.SubProtocol;
        }, "GetCharger to report the 1.6 connection");

        first.Drop();
        await BoundedWait.UntilAsync(
            async () => !(await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as disconnected");

        var disconnected = await GetChargerAsync(ChargerId);
        Assert.False(disconnected.Connected);
        Assert.Equal("Accepted", disconnected.RegistrationStatus);
        Assert.Empty(disconnected.Protocol);

        await using var second = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await BoundedWait.UntilAsync(async () =>
        {
            var charger = await GetChargerAsync(ChargerId);
            return charger.Connected && charger.Protocol == Ocpp16Charger.SubProtocol;
        }, "GetCharger to report the charger as reconnected");

        var heartbeat = await second.HeartbeatAsync();
        Assert.Equal(3, heartbeat[0].GetInt32());
        Assert.True(heartbeat[2].TryGetProperty("currentTime", out _));
    }

    [Fact]
    public async Task RefuseAHeartbeatBeforeTheFirstBootWithSecurityError()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);

        var reply = await charger.HeartbeatAsync();

        Assert.Equal(4, reply[0].GetInt32());
        Assert.Equal("SecurityError", reply[2].GetString());
    }

    [Fact]
    public async Task RejectMalformedPayloadWithFormationViolationAndIgnoreUnknownMessageTypes()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var malformed = await charger.SendCallAsync("StatusNotification", """{"connectorId":1}""");
        Assert.Equal(4, malformed[0].GetInt32());
        Assert.Equal("FormationViolation", malformed[2].GetString());

        const string unknownId = "unknown-type-1";
        await charger.SendRawFrameAsync($"[5,\"{unknownId}\",{{}}]");
        var heartbeat = await charger.HeartbeatAsync();
        Assert.Equal(3, heartbeat[0].GetInt32());
        Assert.True(heartbeat[2].TryGetProperty("currentTime", out _));
        Assert.DoesNotContain(charger.ReceivedFrames, frame => frame[1].GetString() == unknownId);
    }

    [Fact]
    public async Task CloseWithoutASubprotocolWhenTheClientOffersNone()
    {
        await _host.ProvisionChargerAsync("station-no-protocol", Password);
        await using var connection = new OcppWebSocketClient(_ => Task.FromResult("{}"));
        await connection.ConnectAsync(
            _host.WebSocketUri("station-no-protocol"),
            subProtocol: null,
            authorization: OcppWebSocketClient.CreateBasicAuthorization("station-no-protocol", Password));
        connection.StartReceiving();

        Assert.True(string.IsNullOrEmpty(connection.SubProtocol));
        var close = await connection.WaitForCloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WebSocketCloseStatus.ProtocolError, close.Status);
        Assert.False(string.IsNullOrWhiteSpace(close.Description));
    }

    [Fact]
    public async Task AnswerA16AndA201ChargerConnectedAtTheSameTimeInTheirOwnProtocol()
    {
        await _host.ProvisionChargerAsync("station-201", Password);
        await using var charger16 = await Ocpp16Charger.ConnectAsync(_host, "station-16", Password);
        await using var charger201 = await Ocpp201Charger.ConnectAsync(_host, "station-201", Password);

        var boot16 = await charger16.BootAsync();
        Assert.Equal("Accepted", boot16[2].GetProperty("status").GetString());
        var boot201 = await charger201.BootAsync();
        Assert.Equal("Accepted", boot201[2].GetProperty("status").GetString());

        var malformed16 = await charger16.SendCallAsync("StatusNotification", "[]");
        Assert.Equal(4, malformed16[0].GetInt32());
        Assert.Equal("FormationViolation", malformed16[2].GetString());

        var malformed201 = await charger201.SendCallAsync("StatusNotification", "[]");
        Assert.Equal(4, malformed201[0].GetInt32());
        Assert.Equal("FormatViolation", malformed201[2].GetString());

        Assert.Equal(3, (await charger16.HeartbeatAsync())[0].GetInt32());
        Assert.Equal(3, (await charger201.HeartbeatAsync())[0].GetInt32());

        Assert.Equal(Ocpp16Charger.SubProtocol, (await GetChargerAsync("station-16")).Protocol);
        Assert.Equal(Ocpp201Charger.SubProtocol, (await GetChargerAsync("station-201")).Protocol);
    }

    [Fact]
    public async Task ReportTheNewProtocolWhenAChargerReconnectsWithTheOtherProtocol()
    {
        await using var first = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        var boot = await first.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
        await BoundedWait.UntilAsync(async () =>
        {
            var charger = await GetChargerAsync(ChargerId);
            return charger.Connected && charger.Protocol == Ocpp16Charger.SubProtocol;
        }, "GetCharger to report the 1.6 connection");

        first.Drop();
        await BoundedWait.UntilAsync(
            async () => !(await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as disconnected");
        Assert.Empty((await GetChargerAsync(ChargerId)).Protocol);

        await using var second = await Ocpp201Charger.ConnectAsync(_host, ChargerId, Password);
        await BoundedWait.UntilAsync(async () =>
        {
            var charger = await GetChargerAsync(ChargerId);
            return charger.Connected && charger.Protocol == Ocpp201Charger.SubProtocol;
        }, "GetCharger to report the 2.0.1 connection");

        var queried = await GetChargerAsync(ChargerId);
        Assert.Equal(Ocpp201Charger.SubProtocol, queried.Protocol);
        Assert.Equal("Accepted", queried.RegistrationStatus);
        Assert.Equal(3, (await second.HeartbeatAsync())[0].GetInt32());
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
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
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

        await using var reconnected = await Ocpp16Charger.ConnectAsync(_host, ChargerId, NewPassword);
        var reconnectedBoot = await reconnected.BootAsync();
        Assert.Equal("Accepted", reconnectedBoot[2].GetProperty("status").GetString());
    }

    [Fact]
    public async Task CloseTheLiveConnectionWhenTheCredentialIsRevoked()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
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

    [Fact]
    public async Task RunAFullChargeAndEmitLifecycleWebhooks()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var start = await charger.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        Assert.Equal(3, start[0].GetInt32());
        var startPayload = start[2];
        Assert.Equal("Accepted", startPayload.GetProperty("idTagInfo").GetProperty("status").GetString());
        var transactionId = startPayload.GetProperty("transactionId").GetInt32();
        Assert.True(transactionId > 0);

        var meter = await charger.MeterValuesAsync(1, transactionId, StartTime.AddMinutes(5), "150");
        Assert.Equal(3, meter[0].GetInt32());
        Assert.Equal("{}", meter[2].GetRawText());

        var endedAt = StartTime.AddMinutes(10);
        var stop = await charger.StopTransactionAsync(
            transactionId,
            200m,
            endedAt,
            idTag: "deadbeef",
            reason: "Local",
            transactionData: [(endedAt, "200")]);
        Assert.Equal(3, stop[0].GetInt32());
        Assert.Equal("Accepted", stop[2].GetProperty("idTagInfo").GetProperty("status").GetString());

        var startedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionStarted,
            transactionId.ToString());
        var endedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionEnded,
            transactionId.ToString());

        Assert.Equal(ChargerId, startedEvent.ChargerId);
        Assert.False(startedEvent.HasConsumptionWh);
        Assert.False(startedEvent.HasReviewReason);
        Assert.Equal(StartTime, startedEvent.Timestamp.ToDateTime());
        Assert.NotEqual(Guid.Empty, Guid.Parse(startedEvent.AccountId));
        Assert.Equal(ChargerId, endedEvent.ChargerId);
        Assert.True(endedEvent.HasConsumptionWh);
        Assert.Equal(100d, endedEvent.ConsumptionWh);
        Assert.False(endedEvent.HasReviewReason);
        Assert.Equal(endedAt, endedEvent.Timestamp.ToDateTime());

        var stored = Assert.Single(await _host.GetTransactionsAsync(ChargerId));
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(StartTime, stored.StartedAt);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(100m, stored.EnergyWh);
        Assert.Equal(TransactionStopReason.Local, stored.StopReason);
        var samples = await _host.GetSamplesAsync(ChargerId);
        Assert.Equal(2, samples.Count);
        Assert.All(samples, sample => Assert.Equal(stored.Id, sample.TransactionId));
    }

    [Fact]
    public async Task DeliverQueuedOfflineTransactionAfterReconnect()
    {
        var first = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await first.BootAsync();
        first.Drop();
        await BoundedWait.UntilAsync(
            async () => !(await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as disconnected");
        await first.DisposeAsync();

        await using var second = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await BoundedWait.UntilAsync(
            async () => (await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as reconnected");

        var start = await second.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        Assert.Equal(3, start[0].GetInt32());
        var transactionId = start[2].GetProperty("transactionId").GetInt32();
        Assert.True(transactionId > 0);

        var meter = await second.MeterValuesAsync(1, transactionId, StartTime.AddMinutes(5), "150");
        Assert.Equal(3, meter[0].GetInt32());

        var endedAt = StartTime.AddMinutes(10);
        var stop = await second.StopTransactionAsync(
            transactionId,
            200m,
            endedAt,
            idTag: "deadbeef",
            reason: "PowerLoss");
        Assert.Equal(3, stop[0].GetInt32());

        var startedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionStarted,
            transactionId.ToString());
        var endedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionEnded,
            transactionId.ToString());
        Assert.Equal(StartTime, startedEvent.Timestamp.ToDateTime());
        Assert.Equal(endedAt, endedEvent.Timestamp.ToDateTime());
        Assert.True(endedEvent.HasConsumptionWh);
        Assert.Equal(100d, endedEvent.ConsumptionWh);

        var stored = Assert.Single(await _host.GetTransactionsAsync(ChargerId));
        Assert.Equal(StartTime, stored.StartedAt);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(TransactionStopReason.PowerLoss, stored.StopReason);
    }

    [Fact]
    public async Task ReturnTheSameIdOnARetriedStartAndEmitOneEndedWebhookOnARetriedStop()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var firstStart = await charger.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        Assert.Equal(3, firstStart[0].GetInt32());
        var transactionId = firstStart[2].GetProperty("transactionId").GetInt32();
        var secondStart = await charger.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        Assert.Equal(3, secondStart[0].GetInt32());
        Assert.Equal(transactionId, secondStart[2].GetProperty("transactionId").GetInt32());

        await WaitForLifecycleEventAsync(WebhookEventTypes.TransactionStarted, transactionId.ToString());

        var endedAt = StartTime.AddMinutes(10);
        var firstStop = await charger.StopTransactionAsync(transactionId, 200m, endedAt, idTag: "deadbeef");
        var secondStop = await charger.StopTransactionAsync(transactionId, 200m, endedAt, idTag: "deadbeef");
        Assert.Equal(3, firstStop[0].GetInt32());
        Assert.Equal(3, secondStop[0].GetInt32());

        var endedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionEnded,
            transactionId.ToString());
        Assert.Equal(100d, endedEvent.ConsumptionWh);
        await Task.Delay(200);

        var webhooks = _host.Webhooks.Events.Select(captured => captured.Event).ToList();
        Assert.Single(webhooks, webhook => webhook.EventType == WebhookEventTypes.TransactionStarted);
        Assert.Single(webhooks, webhook => webhook.EventType == WebhookEventTypes.TransactionEnded);
        var stored = Assert.Single(await _host.GetTransactionsAsync(ChargerId));
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Null(stored.ReviewReason);
    }

    [Fact]
    public async Task RecordAnUnauthorizedStartWithAnIntegerIdAndItsCharge()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var start = await charger.StartTransactionAsync(1, "NOT-A-TAG", 100m, StartTime);
        Assert.Equal(3, start[0].GetInt32());
        var startPayload = start[2];
        Assert.Equal("Invalid", startPayload.GetProperty("idTagInfo").GetProperty("status").GetString());
        var transactionId = startPayload.GetProperty("transactionId").GetInt32();
        Assert.True(transactionId > 0);

        var stored = Assert.Single(await _host.GetTransactionsAsync(ChargerId));
        Assert.Equal("Invalid", stored.AuthorizationStatus);
        Assert.Equal("NOT-A-TAG", stored.PresentedToken);
        Assert.Equal(StartTime, stored.StartedAt);
        var startedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionStarted,
            transactionId.ToString());
        Assert.Equal(ChargerId, startedEvent.ChargerId);

        var endedAt = StartTime.AddMinutes(10);
        var stop = await charger.StopTransactionAsync(transactionId, 150m, endedAt);
        Assert.Equal(3, stop[0].GetInt32());
        Assert.Equal("{}", stop[2].GetRawText());

        var endedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionEnded,
            transactionId.ToString());
        Assert.True(endedEvent.HasConsumptionWh);
        Assert.Equal(50d, endedEvent.ConsumptionWh);
        stored = Assert.Single(await _host.GetTransactionsAsync(ChargerId));
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(50m, stored.EnergyWh);
    }

    [Fact]
    public async Task MergeAStopWithMinusOneWhenTheIdTagMatches()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var start = await charger.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        var transactionId = start[2].GetProperty("transactionId").GetInt32();
        var endedAt = StartTime.AddMinutes(10);

        var stop = await charger.StopTransactionAsync(-1, 200m, endedAt, idTag: "deadbeef");

        Assert.Equal(3, stop[0].GetInt32());
        Assert.Equal("Accepted", stop[2].GetProperty("idTagInfo").GetProperty("status").GetString());
        var stored = Assert.Single(await _host.GetTransactionsAsync(ChargerId));
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(100m, stored.EnergyWh);
        Assert.Equal("deadbeef", stored.StopToken);
        Assert.False(stored.IdConfirmed);
        Assert.Null(stored.ReviewReason);
        var endedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionEnded,
            transactionId.ToString());
        Assert.Equal(100d, endedEvent.ConsumptionWh);
        Assert.False(endedEvent.HasReviewReason);
    }

    [Fact]
    public async Task StoreAMinusOneStopWithoutIdTagAsUnmatched()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var start = await charger.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        var transactionId = start[2].GetProperty("transactionId").GetInt32();
        var endedAt = StartTime.AddMinutes(10);

        var stop = await charger.StopTransactionAsync(-1, 200m, endedAt);

        Assert.Equal(3, stop[0].GetInt32());
        Assert.Equal("{}", stop[2].GetRawText());
        var transactions = await _host.GetTransactionsAsync(ChargerId);
        Assert.Equal(2, transactions.Count);
        var candidate = Assert.Single(transactions, transaction => transaction.Number == transactionId);
        Assert.Null(candidate.EndedAt);
        Assert.Equal(TransactionReviewReason.PossibleMissedStop, candidate.ReviewReason);
        var unmatched = Assert.Single(transactions, transaction => transaction.Number != transactionId);
        Assert.Null(unmatched.StartedAt);
        Assert.Equal(endedAt, unmatched.EndedAt);
        Assert.Null(unmatched.EnergyWh);
        Assert.Equal(TransactionReviewReason.StopWithoutId, unmatched.ReviewReason);
        Assert.NotNull(unmatched.StopKey);

        var endedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionEnded,
            unmatched.Number.ToString());
        Assert.False(endedEvent.HasConsumptionWh);
        Assert.Equal("StopWithoutId", endedEvent.ReviewReason);
        Assert.DoesNotContain(
            _host.Webhooks.Events,
            captured =>
                captured.Event.EventType == WebhookEventTypes.TransactionEnded &&
                TransactionLifecycleEvent.Parser.ParseFrom(captured.Event.EventData).TransactionId
                    == transactionId.ToString());
    }

    [Fact]
    public async Task StoreMeterValuesOutsideATransaction()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var absent = await charger.MeterValuesAsync(1, null, StartTime, "120");
        Assert.Equal(3, absent[0].GetInt32());
        Assert.Equal("{}", absent[2].GetRawText());
        var minusOne = await charger.MeterValuesAsync(1, -1, StartTime.AddMinutes(1), "130");
        Assert.Equal(3, minusOne[0].GetInt32());
        Assert.Equal("{}", minusOne[2].GetRawText());

        var samples = await _host.GetSamplesAsync(ChargerId);
        Assert.Equal(2, samples.Count);
        Assert.All(samples, sample => Assert.Null(sample.TransactionId));
        Assert.Empty(await _host.GetTransactionsAsync(ChargerId));
    }

    [Fact]
    public async Task ContinueAChargeAfterReconnecting()
    {
        var first = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await first.BootAsync();
        var start = await first.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        var transactionId = start[2].GetProperty("transactionId").GetInt32();
        first.Drop();
        await BoundedWait.UntilAsync(
            async () => !(await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as disconnected");
        await first.DisposeAsync();

        await using var second = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await BoundedWait.UntilAsync(
            async () => (await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as reconnected");

        var meter = await second.MeterValuesAsync(1, transactionId, StartTime.AddMinutes(5), "180");
        Assert.Equal(3, meter[0].GetInt32());
        var endedAt = StartTime.AddMinutes(10);
        var stop = await second.StopTransactionAsync(transactionId, 250m, endedAt, idTag: "deadbeef");
        Assert.Equal(3, stop[0].GetInt32());

        var startedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionStarted,
            transactionId.ToString());
        var endedEvent = await WaitForLifecycleEventAsync(
            WebhookEventTypes.TransactionEnded,
            transactionId.ToString());
        Assert.Equal(ChargerId, startedEvent.ChargerId);
        Assert.Equal(150d, endedEvent.ConsumptionWh);

        var stored = Assert.Single(await _host.GetTransactionsAsync(ChargerId));
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(150m, stored.EnergyWh);
        var sample = Assert.Single(await _host.GetSamplesAsync(ChargerId));
        Assert.Equal(stored.Id, sample.TransactionId);
        Assert.Equal(180m, sample.Value);
    }

    private async Task<TransactionLifecycleEvent> WaitForLifecycleEventAsync(
        string eventType,
        string transactionId)
    {
        TransactionLifecycleEvent? match = null;
        await BoundedWait.UntilAsync(
            () =>
            {
                foreach (var captured in _host.Webhooks.Events)
                {
                    if (captured.Event.EventType != eventType)
                    {
                        continue;
                    }

                    var payload = TransactionLifecycleEvent.Parser.ParseFrom(captured.Event.EventData);
                    if (payload.TransactionId != transactionId)
                    {
                        continue;
                    }

                    match = payload;
                    return true;
                }

                return false;
            },
            $"webhook {eventType} for transaction {transactionId}");
        return match!;
    }

    private async Task AssertConnectionRejectedAsync(string chargerId, string password, string statusCode)
    {
        await using var connection = new OcppWebSocketClient(_ => Task.FromResult("{}"));
        var exception = await Assert.ThrowsAsync<WebSocketException>(() => connection.ConnectAsync(
            _host.WebSocketUri(chargerId),
            Ocpp16Charger.SubProtocol,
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
}
