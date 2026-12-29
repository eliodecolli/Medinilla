using Medinilla.Core.Events;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Services;

namespace Medinilla.Core.Tests;

public class EventMappersShould
{
    private static readonly Guid AccountId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly DateTime Timestamp =
        new(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void MapBootupPresenceAndNamesWithoutIo()
    {
        var payload = new BootupEventMapper().Map(
            AccountId,
            "station-1",
            new ChargerBoot("PowerUp", "Vendor", "Model", SerialNumber: "serial-1"),
            Timestamp);

        Assert.Equal("station-1", payload.ChargerId);
        Assert.Equal(AccountId.ToString("D"), payload.AccountId);
        Assert.Equal("PowerUp", payload.BootReason);
        Assert.Equal("Vendor", payload.VendorName);
        Assert.Equal("Model", payload.Model);
        Assert.True(payload.HasSerialNumber);
        Assert.False(payload.HasFirmwareVersion);
        Assert.Equal(Timestamp, payload.Timestamp.ToDateTime());
    }

    [Fact]
    public void MapStatusIdentityAndReportedTimestamp()
    {
        var payload = new StatusNotificationEventMapper().Map(
            new StatusNotificationSnapshot(
                "station-1",
                AccountId,
                2,
                1,
                ConnectorStatus.Available,
                new DateTime(2026, 11, 14, 10, 30, 0, DateTimeKind.Utc)));

        Assert.Equal("station-1", payload.ChargerId);
        Assert.Equal(AccountId.ToString("D"), payload.AccountId);
        Assert.Equal(2, payload.EvseId);
        Assert.Equal(1, payload.ConnectorId);
        Assert.Equal("Available", payload.ConnectorStatus);
        Assert.Equal(Timestamp, payload.Timestamp.ToDateTime());
    }

    [Fact]
    public void MapTransactionLifecycleOptionalConsumption()
    {
        var mapper = new TransactionLifecycleEventMapper();

        var withoutConsumption = mapper.Map(
            new TransactionLifecycleSnapshot("station-1", AccountId, "transaction-1", null, Timestamp));
        var withConsumption = mapper.Map(
            new TransactionLifecycleSnapshot("station-1", AccountId, "transaction-1", 12.5m, Timestamp));
        var reviewed = mapper.Map(
            new TransactionLifecycleSnapshot(
                "station-1", AccountId, "transaction-1", null, Timestamp, "UnknownTransactionId"));

        Assert.Equal(AccountId.ToString("D"), withoutConsumption.AccountId);
        Assert.False(withoutConsumption.HasConsumptionWh);
        Assert.False(withoutConsumption.HasReviewReason);
        Assert.True(withConsumption.HasConsumptionWh);
        Assert.Equal(12.5, withConsumption.ConsumptionWh);
        Assert.Equal(Timestamp, withConsumption.Timestamp.ToDateTime());
        Assert.True(reviewed.HasReviewReason);
        Assert.Equal("UnknownTransactionId", reviewed.ReviewReason);
    }

    [Fact]
    public void MapRegistrationInventoryPreservingUnknownConnectorTypes()
    {
        var payload = new ChargerRegistrationCompletedEventMapper().Map(
            new ChargerRegistrationSnapshot(
                "station-1",
                AccountId,
                [
                    new RegisteredConnectorSnapshot(2, 1, null),
                    new RegisteredConnectorSnapshot(1, 2, "Type2"),
                ],
                Timestamp));

        Assert.Equal("station-1", payload.ChargerId);
        Assert.Equal(AccountId.ToString("D"), payload.AccountId);
        Assert.Equal(Timestamp, payload.Timestamp.ToDateTime());
        Assert.Collection(
            payload.Connectors,
            first =>
            {
                Assert.Equal(1, first.EvseId);
                Assert.Equal(2, first.ConnectorId);
                Assert.True(first.HasConnectorType);
                Assert.Equal("Type2", first.ConnectorType);
            },
            second =>
            {
                Assert.Equal(2, second.EvseId);
                Assert.Equal(1, second.ConnectorId);
                Assert.False(second.HasConnectorType);
            });
    }
}
