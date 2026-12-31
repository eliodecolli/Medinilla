using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Medinilla.Adapters.Grpc.Contracts;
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
    public async Task AuthorizeAKnownTagCaseInsensitivelyAndRejectAnUnknownTag()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var accepted = await charger.AuthorizeAsync("DEADBEEF");
        Assert.Equal(3, accepted[0].GetInt32());
        Assert.Equal("Accepted", accepted[2].GetProperty("idTagInfo").GetProperty("status").GetString());

        var unknown = await charger.AuthorizeAsync("NOT-A-TAG");
        Assert.Equal(3, unknown[0].GetInt32());
        Assert.Equal("Invalid", unknown[2].GetProperty("idTagInfo").GetProperty("status").GetString());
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
        await using var connection = new OcppWebSocketClient(_ => Task.FromResult<string?>("{}"));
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

        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(StartTime, stored.StartedAt);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(100m, stored.EnergyWh);
        Assert.Equal(TransactionStopReason.Local, stored.StopReason);
        var samples = await _host.GetOcpp16SamplesAsync(ChargerId);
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

        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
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
        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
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

        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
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
        stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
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
        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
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
        var transactions = await _host.GetOcpp16TransactionsAsync(ChargerId);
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

        var samples = await _host.GetOcpp16SamplesAsync(ChargerId);
        Assert.Equal(2, samples.Count);
        Assert.All(samples, sample => Assert.Null(sample.TransactionId));
        Assert.Empty(await _host.GetOcpp16TransactionsAsync(ChargerId));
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

        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(150m, stored.EnergyWh);
        var sample = Assert.Single(await _host.GetOcpp16SamplesAsync(ChargerId));
        Assert.Equal(stored.Id, sample.TransactionId);
        Assert.Equal(180m, sample.Value);
    }

    [Fact]
    public async Task RunARemoteStartToFinishedChargeWithTheIssuedToken()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(call.Action switch
        {
            "RemoteStartTransaction" => """{"status":"Accepted"}""",
            _ => "{}",
        });

        var authorizationUserId = await _host.GetAuthorizationUserIdAsync(ChargerId);
        var start = await _host.OcppClient.RequestStartTransactionAsync(new RequestStartTransactionRequest
        {
            ClientIdentifier = ChargerId,
            AuthorizationUserId = authorizationUserId.ToString("D"),
            DurationSeconds = 3600,
            RemoteStartId = 42,
            ConnectorId = 1,
        });

        Assert.False(start.Error.HasError);
        Assert.True(Guid.TryParse(start.CorrelationId, out _));
        Assert.Equal("Central", start.Token.Type);
        var token = start.Token.Token;
        Assert.Equal(20, token.Length);

        var remoteStartCall = await charger.WaitForCallAsync("RemoteStartTransaction");
        AssertCall(
            remoteStartCall,
            start.CorrelationId,
            "RemoteStartTransaction",
            $$"""{"connectorId":1,"idTag":"{{token}}"}""");
        await WaitForExecutionAsync(start.CorrelationId, "RemoteStartTransaction", false, "Accepted");

        var startedAt = StartTime;
        var startReply = await charger.StartTransactionAsync(1, token, 100m, startedAt);
        Assert.Equal(3, startReply[0].GetInt32());
        Assert.Equal("Accepted", startReply[2].GetProperty("idTagInfo").GetProperty("status").GetString());
        var transactionId = startReply[2].GetProperty("transactionId").GetInt32();
        Assert.True(transactionId > 0);

        var meter = await charger.MeterValuesAsync(1, transactionId, startedAt.AddMinutes(5), "150");
        Assert.Equal(3, meter[0].GetInt32());

        var endedAt = startedAt.AddMinutes(10);
        var stop = await charger.StopTransactionAsync(transactionId, 200m, endedAt, idTag: token, reason: "Local");
        Assert.Equal(3, stop[0].GetInt32());
        Assert.Equal("Accepted", stop[2].GetProperty("idTagInfo").GetProperty("status").GetString());

        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
        Assert.Equal(transactionId, stored.Number);
        Assert.Equal(token, stored.PresentedToken);
        Assert.NotNull(stored.IdTokenId);
        Assert.Equal("Accepted", stored.AuthorizationStatus);
        Assert.Equal(startedAt, stored.StartedAt);
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(100m, stored.EnergyWh);
        Assert.Equal(TransactionStopReason.Local, stored.StopReason);
    }

    [Fact]
    public async Task StopARunningChargeThroughTheRemoteStopCommand()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(call.Action switch
        {
            "RemoteStopTransaction" => """{"status":"Accepted"}""",
            _ => "{}",
        });

        var start = await charger.StartTransactionAsync(1, "deadbeef", 100m, StartTime);
        var transactionId = start[2].GetProperty("transactionId").GetInt32();

        var stopResponse = await _host.OcppClient.RequestStopTransactionAsync(new RequestStopTransactionRequest
        {
            ClientIdentifier = ChargerId,
            TransactionId = transactionId.ToString(CultureInfo.InvariantCulture),
        });

        Assert.False(stopResponse.Error.HasError);
        Assert.True(Guid.TryParse(stopResponse.CorrelationId, out _));
        var stopCall = await charger.WaitForCallAsync("RemoteStopTransaction");
        AssertCall(
            stopCall,
            stopResponse.CorrelationId,
            "RemoteStopTransaction",
            $$"""{"transactionId":{{transactionId}}}""");
        await WaitForExecutionAsync(stopResponse.CorrelationId, "RemoteStopTransaction", false, "Accepted");

        var endedAt = StartTime.AddMinutes(10);
        var stop = await charger.StopTransactionAsync(
            transactionId,
            220m,
            endedAt,
            idTag: "deadbeef",
            reason: "Remote");
        Assert.Equal(3, stop[0].GetInt32());

        var stored = Assert.Single(await _host.GetOcpp16TransactionsAsync(ChargerId));
        Assert.Equal(endedAt, stored.EndedAt);
        Assert.Equal(120m, stored.EnergyWh);
        Assert.Equal(TransactionStopReason.Remote, stored.StopReason);
        Assert.Null(stored.ReviewReason);
    }

    [Fact]
    public async Task SendBothResetsWithTheirOnePointSixPayloads()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "Reset" ? """{"status":"Accepted"}""" : "{}");

        var soft = await _host.OcppClient.ResetAsync(new ResetRequest
        {
            ClientIdentifier = ChargerId,
            Type = ResetType.Graceful,
        });
        Assert.False(soft.Error.HasError);
        Assert.True(Guid.TryParse(soft.CorrelationId, out _));
        var softCall = await charger.WaitForCallAsync("Reset");
        AssertCall(softCall, soft.CorrelationId, "Reset", """{"type":"Soft"}""");
        await WaitForExecutionAsync(soft.CorrelationId, "Reset", false, "Accepted");

        var hard = await _host.OcppClient.ResetAsync(new ResetRequest
        {
            ClientIdentifier = ChargerId,
            Type = ResetType.Forced,
        });
        Assert.False(hard.Error.HasError);
        Assert.True(Guid.TryParse(hard.CorrelationId, out _));
        var hardCall = await charger.WaitForCallAsync(
            "Reset",
            call => call[1].GetString() == hard.CorrelationId);
        AssertCall(hardCall, hard.CorrelationId, "Reset", """{"type":"Hard"}""");
        await WaitForExecutionAsync(hard.CorrelationId, "Reset", false, "Accepted");
    }

    [Fact]
    public async Task ReadAndChangeConfigurationThroughTheOnePointSixCalls()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(call.Action switch
        {
            "GetConfiguration" =>
                """{"configurationKey":[{"key":"HeartbeatInterval","readonly":false,"value":"30"}],"unknownKey":["OldKey"]}""",
            "ChangeConfiguration" => """{"status":"Accepted"}""",
            _ => "{}",
        });

        var get = await _host.Ocpp16Client.GetConfigurationAsync(new GetConfigurationRequest
        {
            ClientIdentifier = ChargerId,
            Key = { "HeartbeatInterval", "OldKey" },
        });
        Assert.False(get.Error.HasError);
        Assert.True(Guid.TryParse(get.CorrelationId, out _));
        var getCall = await charger.WaitForCallAsync("GetConfiguration");
        AssertCall(
            getCall,
            get.CorrelationId,
            "GetConfiguration",
            """{"key":["HeartbeatInterval","OldKey"]}""");
        await WaitForExecutionAsync(get.CorrelationId, "GetConfiguration", false, "");

        var initial = Assert.Single(await _host.GetStoredConfigurationAsync(ChargerId));
        Assert.Equal("HeartbeatInterval", initial.Key);
        Assert.Equal("30", initial.Value);
        Assert.False(initial.ReadOnly);
        Assert.False(initial.RebootRequired);
        var initialUpdatedAt = initial.UpdatedAt;

        var change = await _host.Ocpp16Client.ChangeConfigurationAsync(new ChangeConfigurationRequest
        {
            ClientIdentifier = ChargerId,
            Key = "HeartbeatInterval",
            Value = "60",
        });
        Assert.False(change.Error.HasError);
        Assert.True(Guid.TryParse(change.CorrelationId, out _));
        var changeCall = await charger.WaitForCallAsync("ChangeConfiguration");
        AssertCall(
            changeCall,
            change.CorrelationId,
            "ChangeConfiguration",
            """{"key":"HeartbeatInterval","value":"60"}""");
        await WaitForExecutionAsync(change.CorrelationId, "ChangeConfiguration", false, "Accepted");

        Assert.Empty(await _host.GetPendingConfigurationChangesAsync(ChargerId));
        var updated = Assert.Single(await _host.GetStoredConfigurationAsync(ChargerId));
        Assert.Equal("60", updated.Value);
        Assert.False(updated.RebootRequired);
        Assert.True(updated.UpdatedAt >= initialUpdatedAt);
        var listed = await _host.Ocpp16Client.ListStoredConfigurationAsync(
            new ListStoredConfigurationRequest { ClientIdentifier = ChargerId });
        Assert.False(listed.Error.HasError);
        var listedKey = Assert.Single(listed.ConfigurationKey);
        Assert.Equal("HeartbeatInterval", listedKey.Key);
        Assert.Equal("60", listedKey.Value);
    }

    [Fact]
    public async Task UnlockAConnectorThroughTheOnePointSixCall()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "UnlockConnector" ? """{"status":"Unlocked"}""" : "{}");

        var unlock = await _host.Ocpp16Client.UnlockConnectorAsync(new UnlockConnectorRequest
        {
            ClientIdentifier = ChargerId,
            ConnectorId = 2,
        });
        Assert.False(unlock.Error.HasError);
        Assert.True(Guid.TryParse(unlock.CorrelationId, out _));
        var call = await charger.WaitForCallAsync("UnlockConnector");
        AssertCall(call, unlock.CorrelationId, "UnlockConnector", """{"connectorId":2}""");
        await WaitForExecutionAsync(unlock.CorrelationId, "UnlockConnector", false, "Unlocked");
    }

    [Fact]
    public async Task ChangeAvailabilityThroughTheOnePointSixCall()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "ChangeAvailability" ? """{"status":"Accepted"}""" : "{}");

        var availability = await _host.Ocpp16Client.ChangeAvailabilityAsync(
            new ChangeAvailabilityRequest
            {
                ClientIdentifier = ChargerId,
                ConnectorId = 0,
                Type = AvailabilityType.Inoperative,
            });
        Assert.False(availability.Error.HasError);
        Assert.True(Guid.TryParse(availability.CorrelationId, out _));
        var call = await charger.WaitForCallAsync("ChangeAvailability");
        AssertCall(
            call,
            availability.CorrelationId,
            "ChangeAvailability",
            """{"connectorId":0,"type":"Inoperative"}""");
        await WaitForExecutionAsync(availability.CorrelationId, "ChangeAvailability", false, "Accepted");
    }

    [Fact]
    public async Task ClearCacheThroughTheOnePointSixCall()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "ClearCache" ? """{"status":"Accepted"}""" : "{}");

        var clear = await _host.Ocpp16Client.ClearCacheAsync(new ClearCacheRequest
        {
            ClientIdentifier = ChargerId,
        });
        Assert.False(clear.Error.HasError);
        Assert.True(Guid.TryParse(clear.CorrelationId, out _));
        var call = await charger.WaitForCallAsync("ClearCache");
        AssertCall(call, clear.CorrelationId, "ClearCache", "{}");
        await WaitForExecutionAsync(clear.CorrelationId, "ClearCache", false, "Accepted");
    }

    [Fact]
    public async Task RotateTheAuthorizationKeyWhenTheChargerAcceptsIt()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "ChangeConfiguration" ? """{"status":"Accepted"}""" : "{}");

        var rotation = await _host.Ocpp16Client.RotateAuthorizationKeyAsync(
            new RotateAuthorizationKeyRequest { ClientIdentifier = ChargerId });
        Assert.False(rotation.Error.HasError);
        Assert.True(Guid.TryParse(rotation.CorrelationId, out _));
        var call = await charger.WaitForCallAsync("ChangeConfiguration");
        var keyHex = AssertRotationKeyCall(call, rotation.CorrelationId);
        var newKey = Convert.FromHexString(keyHex);
        await WaitForExecutionAsync(rotation.CorrelationId, "ChangeConfiguration", false, "Accepted");

        var close = await charger.WaitForCloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WebSocketCloseStatus.NormalClosure, close.Status);
        Assert.Equal("Credential changed", close.Description);
        await AssertConnectionRejectedAsync(ChargerId, Password, "401");

        await using var reconnected = await Ocpp16Charger.ConnectWithKeyAsync(_host, ChargerId, newKey);
        var boot = await reconnected.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());

        var credential = await _host.GetCredentialAsync(ChargerId);
        Assert.Equal(2, credential.KeyVersion);
        Assert.Null(credential.PendingKeyVersion);
        Assert.Null(credential.PendingMessageId);
        Assert.Empty(await _host.GetPendingConfigurationChangesAsync(ChargerId));
        Assert.DoesNotContain(await _host.GetStoredConfigurationAsync(ChargerId), key => key.Key == "AuthorizationKey");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task LetAChargerLogInWithTheHexadecimalTextOfItsNewKey(bool accepts, bool upperCase)
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = _ => Task.FromResult<string?>(accepts ? """{"status":"Accepted"}""" : null);

        var rotation = await _host.Ocpp16Client.RotateAuthorizationKeyAsync(
            new RotateAuthorizationKeyRequest { ClientIdentifier = ChargerId });
        var call = await charger.WaitForCallAsync("ChangeConfiguration");
        var keyHex = AssertRotationKeyCall(call, rotation.CorrelationId);
        if (accepts)
        {
            await charger.WaitForCloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }

        await using var reconnected = await Ocpp16Charger.ConnectAsync(
            _host, ChargerId, upperCase ? keyHex.ToUpperInvariant() : keyHex);
        var boot = await reconnected.BootAsync();

        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
        var credential = await _host.GetCredentialAsync(ChargerId);
        Assert.Equal(2, credential.KeyVersion);
        Assert.Null(credential.PendingKeyVersion);
        await AssertConnectionRejectedAsync(ChargerId, Password, "401");
        await AssertConnectionRejectedAsync(ChargerId, new string('a', 40), "401");
    }

    [Fact]
    public async Task KeepTheOldKeyWhenTheChargerRejectsTheRotation()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "ChangeConfiguration" ? """{"status":"Rejected"}""" : "{}");

        var rotation = await _host.Ocpp16Client.RotateAuthorizationKeyAsync(
            new RotateAuthorizationKeyRequest { ClientIdentifier = ChargerId });
        Assert.False(rotation.Error.HasError);
        Assert.True(Guid.TryParse(rotation.CorrelationId, out _));
        var call = await charger.WaitForCallAsync("ChangeConfiguration");
        var keyHex = AssertRotationKeyCall(call, rotation.CorrelationId);
        var newKey = Convert.FromHexString(keyHex);
        await WaitForExecutionAsync(rotation.CorrelationId, "ChangeConfiguration", true, "Rejected");

        var heartbeat = await charger.HeartbeatAsync();
        Assert.Equal(3, heartbeat[0].GetInt32());
        var credential = await _host.GetCredentialAsync(ChargerId);
        Assert.Equal(1, credential.KeyVersion);
        Assert.Null(credential.PendingKeyVersion);
        await AssertConnectionRejectedAsync(ChargerId, newKey, "401");

        await using var oldLogin = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        var boot = await oldLogin.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
    }

    [Fact]
    public async Task KeepBothKeysUsableBeforeTheChargerRepliesToTheRotation()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "ChangeConfiguration" ? null : "{}");

        var rotation = await _host.Ocpp16Client.RotateAuthorizationKeyAsync(
            new RotateAuthorizationKeyRequest { ClientIdentifier = ChargerId });
        Assert.False(rotation.Error.HasError);
        Assert.True(Guid.TryParse(rotation.CorrelationId, out _));
        var call = await charger.WaitForCallAsync("ChangeConfiguration");
        var keyHex = AssertRotationKeyCall(call, rotation.CorrelationId);
        var newKey = Convert.FromHexString(keyHex);
        await WaitForExecutionAsync(rotation.CorrelationId, "ChangeConfiguration", false, "", expectedCompleted: false);

        var heartbeat = await charger.HeartbeatAsync();
        Assert.Equal(3, heartbeat[0].GetInt32());
        await using var oldLogin = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        var oldBoot = await oldLogin.BootAsync();
        Assert.Equal("Accepted", oldBoot[2].GetProperty("status").GetString());
        var pendingCredential = await _host.GetCredentialAsync(ChargerId);
        Assert.Equal(1, pendingCredential.KeyVersion);
        Assert.Equal(2, pendingCredential.PendingKeyVersion);

        await using var newLogin = await Ocpp16Charger.ConnectWithKeyAsync(_host, ChargerId, newKey);
        var newBoot = await newLogin.BootAsync();
        Assert.Equal("Accepted", newBoot[2].GetProperty("status").GetString());
        var promoted = await _host.GetCredentialAsync(ChargerId);
        Assert.Equal(2, promoted.KeyVersion);
        Assert.Null(promoted.PendingKeyVersion);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SurviveALostRotationReplyFollowedByALoginWithEitherKey(bool loginWithNewKey)
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();
        charger.OnCall = call => Task.FromResult<string?>(
            call.Action == "ChangeConfiguration" ? null : "{}");

        var rotation = await _host.Ocpp16Client.RotateAuthorizationKeyAsync(
            new RotateAuthorizationKeyRequest { ClientIdentifier = ChargerId });
        Assert.False(rotation.Error.HasError);
        Assert.True(Guid.TryParse(rotation.CorrelationId, out _));
        var call = await charger.WaitForCallAsync("ChangeConfiguration");
        var keyHex = AssertRotationKeyCall(call, rotation.CorrelationId);
        var newKey = Convert.FromHexString(keyHex);
        charger.Drop();
        await BoundedWait.UntilAsync(
            async () => !(await GetChargerAsync(ChargerId)).Connected,
            "GetCharger to report the charger as disconnected");
        await WaitForExecutionAsync(rotation.CorrelationId, "ChangeConfiguration", true, "GenericError");

        if (loginWithNewKey)
        {
            await using var newLogin = await Ocpp16Charger.ConnectWithKeyAsync(_host, ChargerId, newKey);
            var boot = await newLogin.BootAsync();
            Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
            var credential = await _host.GetCredentialAsync(ChargerId);
            Assert.Equal(2, credential.KeyVersion);
            Assert.Null(credential.PendingKeyVersion);
            await AssertConnectionRejectedAsync(ChargerId, Password, "401");
        }
        else
        {
            await using var oldLogin = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
            var oldBoot = await oldLogin.BootAsync();
            Assert.Equal("Accepted", oldBoot[2].GetProperty("status").GetString());
            var pending = await _host.GetCredentialAsync(ChargerId);
            Assert.Equal(1, pending.KeyVersion);
            Assert.Equal(2, pending.PendingKeyVersion);

            await using var newLogin = await Ocpp16Charger.ConnectWithKeyAsync(_host, ChargerId, newKey);
            var newBoot = await newLogin.BootAsync();
            Assert.Equal("Accepted", newBoot[2].GetProperty("status").GetString());
            var promoted = await _host.GetCredentialAsync(ChargerId);
            Assert.Equal(2, promoted.KeyVersion);
            Assert.Null(promoted.PendingKeyVersion);
            await AssertConnectionRejectedAsync(ChargerId, Password, "401");
        }
    }

    [Fact]
    public async Task RejectEveryOnePointSixCallToAChargerConnectedWithTwoPointZeroOne()
    {
        const string charger201Id = "station-201";
        await _host.ProvisionChargerAsync(charger201Id, Password);
        await using var charger = await Ocpp201Charger.ConnectAsync(_host, charger201Id, Password);
        var boot = await charger.BootAsync();
        Assert.Equal("Accepted", boot[2].GetProperty("status").GetString());
        await BoundedWait.UntilAsync(async () =>
        {
            var connected = await GetChargerAsync(charger201Id);
            return connected.Connected && connected.Protocol == Ocpp201Charger.SubProtocol;
        }, "GetCharger to report the 2.0.1 connection");

        var get = await _host.Ocpp16Client.GetConfigurationAsync(new GetConfigurationRequest
        {
            ClientIdentifier = charger201Id,
            Key = { "HeartbeatInterval" },
        });
        AssertProtocolError(get.Error, get.CorrelationId, "GetConfiguration", charger201Id, Ocpp201Charger.SubProtocol, Ocpp16Charger.SubProtocol);

        var change = await _host.Ocpp16Client.ChangeConfigurationAsync(new ChangeConfigurationRequest
        {
            ClientIdentifier = charger201Id,
            Key = "HeartbeatInterval",
            Value = "60",
        });
        AssertProtocolError(change.Error, change.CorrelationId, "ChangeConfiguration", charger201Id, Ocpp201Charger.SubProtocol, Ocpp16Charger.SubProtocol);

        var unlock = await _host.Ocpp16Client.UnlockConnectorAsync(new UnlockConnectorRequest
        {
            ClientIdentifier = charger201Id,
            ConnectorId = 1,
        });
        AssertProtocolError(unlock.Error, unlock.CorrelationId, "UnlockConnector", charger201Id, Ocpp201Charger.SubProtocol, Ocpp16Charger.SubProtocol);

        var availability = await _host.Ocpp16Client.ChangeAvailabilityAsync(new ChangeAvailabilityRequest
        {
            ClientIdentifier = charger201Id,
            ConnectorId = 0,
            Type = AvailabilityType.Operative,
        });
        AssertProtocolError(availability.Error, availability.CorrelationId, "ChangeAvailability", charger201Id, Ocpp201Charger.SubProtocol, Ocpp16Charger.SubProtocol);

        var clear = await _host.Ocpp16Client.ClearCacheAsync(new ClearCacheRequest
        {
            ClientIdentifier = charger201Id,
        });
        AssertProtocolError(clear.Error, clear.CorrelationId, "ClearCache", charger201Id, Ocpp201Charger.SubProtocol, Ocpp16Charger.SubProtocol);

        var rotate = await _host.Ocpp16Client.RotateAuthorizationKeyAsync(new RotateAuthorizationKeyRequest
        {
            ClientIdentifier = charger201Id,
        });
        AssertProtocolError(rotate.Error, rotate.CorrelationId, "ChangeConfiguration", charger201Id, Ocpp201Charger.SubProtocol, Ocpp16Charger.SubProtocol);

        var heartbeat = await charger.HeartbeatAsync();
        Assert.Equal(3, heartbeat[0].GetInt32());
        Assert.DoesNotContain(charger.ReceivedFrames, frame => frame[0].GetInt32() == 2);
        Assert.Empty(await _host.GetPendingConfigurationChangesAsync(charger201Id));
        var credential = await _host.GetCredentialAsync(charger201Id);
        Assert.Equal(1, credential.KeyVersion);
        Assert.Null(credential.PendingKeyVersion);
    }

    [Fact]
    public async Task RejectEveryTwoPointZeroOneOnlyCallToAChargerConnectedWithOnePointSix()
    {
        await using var charger = await Ocpp16Charger.ConnectAsync(_host, ChargerId, Password);
        await charger.BootAsync();

        var set = await _host.OcppClient.SetVariablesAsync(new SetVariablesRequest
        {
            ClientIdentifier = ChargerId,
        });
        AssertProtocolError(set.Error, set.CorrelationId, "SetVariables", ChargerId, Ocpp16Charger.SubProtocol, Ocpp201Charger.SubProtocol);

        var get = await _host.OcppClient.GetVariablesAsync(new GetVariablesRequest
        {
            ClientIdentifier = ChargerId,
        });
        AssertProtocolError(get.Error, get.CorrelationId, "GetVariables", ChargerId, Ocpp16Charger.SubProtocol, Ocpp201Charger.SubProtocol);

        var report = await _host.OcppClient.GetBaseReportAsync(new GetBaseReportRequest
        {
            ClientIdentifier = ChargerId,
            ReportBase = "FullInventory",
        });
        AssertProtocolError(report.Error, report.CorrelationId, "GetBaseReport", ChargerId, Ocpp16Charger.SubProtocol, Ocpp201Charger.SubProtocol);

        var heartbeat = await charger.HeartbeatAsync();
        Assert.Equal(3, heartbeat[0].GetInt32());
        Assert.DoesNotContain(charger.ReceivedFrames, frame => frame[0].GetInt32() == 2);
    }

    private async Task<CommandExecution> WaitForExecutionAsync(
        string correlationId,
        string expectedAction,
        bool expectedError,
        string expectedMessage,
        bool expectedCompleted = true)
    {
        CommandExecution? match = null;
        await BoundedWait.UntilAsync(async () =>
        {
            var fetched = await _host.OcppClient.FetchExecutedCommandsAsync(new FetchExecutedCommandsRequest
            {
                ClientIdentifier = ChargerId,
            });
            match = fetched.Executions.FirstOrDefault(execution =>
                execution.CorrelationId == correlationId && execution.Completed == expectedCompleted);
            return match is not null;
        }, $"execution {expectedAction} for {correlationId}");

        Assert.Equal(expectedAction, match!.ActionName);
        Assert.Equal(expectedError, match.Error);
        Assert.Equal(expectedMessage, match.ErrorMessage);
        Assert.Equal(expectedCompleted, match.Completed);
        return match;
    }

    private static void AssertCall(
        JsonElement frame,
        string correlationId,
        string action,
        string expectedPayload)
    {
        Assert.Equal(2, frame[0].GetInt32());
        Assert.Equal(correlationId, frame[1].GetString());
        Assert.Equal(action, frame[2].GetString());
        Assert.Equal(expectedPayload, frame[3].GetRawText());
    }

    private static string AssertRotationKeyCall(JsonElement frame, string correlationId)
    {
        Assert.Equal(2, frame[0].GetInt32());
        Assert.Equal(correlationId, frame[1].GetString());
        Assert.Equal("ChangeConfiguration", frame[2].GetString());
        var payload = frame[3];
        Assert.Equal(2, payload.EnumerateObject().Count());
        Assert.Equal("AuthorizationKey", payload.GetProperty("key").GetString());
        var key = payload.GetProperty("value").GetString()!;
        Assert.Matches("^[0-9a-f]{40}$", key);
        Assert.Equal($$"""{"key":"AuthorizationKey","value":"{{key}}"}""", payload.GetRawText());
        Assert.Equal(20, Convert.FromHexString(key).Length);
        return key;
    }

    private static void AssertProtocolError(
        Error error,
        string correlationId,
        string action,
        string chargerId,
        string actualProtocol,
        string requiredProtocol)
    {
        Assert.True(error.HasError);
        Assert.Equal(
            $"Charger '{chargerId}' is connected with protocol '{actualProtocol}', " +
            $"but action '{action}' requires protocol '{requiredProtocol}'.",
            error.Message);
        Assert.True(Guid.TryParse(correlationId, out _));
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

    private Task AssertConnectionRejectedAsync(string chargerId, string password, string statusCode) =>
        AssertConnectionRejectedWithHeaderAsync(
            chargerId,
            OcppWebSocketClient.CreateBasicAuthorization(chargerId, password),
            statusCode);

    private Task AssertConnectionRejectedAsync(string chargerId, byte[] key, string statusCode) =>
        AssertConnectionRejectedWithHeaderAsync(
            chargerId,
            OcppWebSocketClient.CreateBasicAuthorization(chargerId, key),
            statusCode);

    private async Task AssertConnectionRejectedWithHeaderAsync(
        string chargerId,
        string authorization,
        string statusCode)
    {
        await using var connection = new OcppWebSocketClient(_ => Task.FromResult<string?>("{}"));
        var exception = await Assert.ThrowsAsync<WebSocketException>(() => connection.ConnectAsync(
            _host.WebSocketUri(chargerId),
            Ocpp16Charger.SubProtocol,
            authorization));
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
