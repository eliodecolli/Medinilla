using Medinilla.Core.Services;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Adapters.Grpc.Mapping;

namespace Medinilla.Adapters.Grpc.Tests;

public class ChargerMappingShould
{
    [Fact]
    public void MapTheReadModelToTheProtoResponse()
    {
        var charger = CreateCharger(new ConnectorReadModel(1, 2, ConnectorStatus.Available, "CCS2", DateTime.UtcNow));

        var mapped = MedinillaMapping.MapCharger(charger);

        Assert.Equal("station-1", mapped.ClientIdentifier);
        Assert.Equal("Model", mapped.Model);
        Assert.Equal("Vendor", mapped.Vendor);
        Assert.Equal("Accepted", mapped.RegistrationStatus);
        Assert.True(mapped.Connected);
        Assert.Equal("ocpp1.6", mapped.Protocol);
        var mappedConnector = Assert.Single(mapped.Connectors);
        Assert.Equal("CCS2", mappedConnector.ConnectorType);
        Assert.Equal(1, mappedConnector.EvseId);
        Assert.Equal(2, mappedConnector.ConnectorId);
        Assert.Equal("Available", mappedConnector.ConnectorStatus);
    }

    [Fact]
    public void MapStationAndConnectorStatusAndFaultFields()
    {
        var statusUpdatedAt = new DateTime(2026, 11, 14, 10, 31, 0, DateTimeKind.Utc);
        var charger = CreateCharger(new ConnectorReadModel(
                2,
                1,
                ConnectorStatus.Faulted,
                "CCS2",
                DateTime.UtcNow,
                "E1",
                "V1",
                "V2",
                "info")) with
        {
            Status = ConnectorStatus.Faulted,
            ErrorCode = "SE1",
            VendorErrorCode = "SV1",
            VendorId = "SV2",
            Info = "sinfo",
            StatusUpdatedAt = statusUpdatedAt,
        };

        var mapped = MedinillaMapping.MapCharger(charger);

        Assert.Equal("Faulted", mapped.Status);
        Assert.Equal("SE1", mapped.ErrorCode);
        Assert.Equal("SV1", mapped.VendorErrorCode);
        Assert.Equal("SV2", mapped.VendorId);
        Assert.Equal("sinfo", mapped.Info);
        Assert.Equal(statusUpdatedAt, mapped.StatusUpdatedAt.ToDateTime());
        var mappedConnector = Assert.Single(mapped.Connectors);
        Assert.Equal("Faulted", mappedConnector.ConnectorStatus);
        Assert.Equal("E1", mappedConnector.ErrorCode);
        Assert.Equal("V1", mappedConnector.VendorErrorCode);
        Assert.Equal("V2", mappedConnector.VendorId);
        Assert.Equal("info", mappedConnector.Info);
    }

    [Fact]
    public void LeaveOptionalFieldsEmptyWhenTheReadModelHasNone()
    {
        var charger = CreateCharger(new ConnectorReadModel(null, 1, ConnectorStatus.Available, null, DateTime.UtcNow)) with
        {
            Alias = null,
            Location = null,
            LatestBootNotificationReason = null,
            Protocol = null,
        };

        var mapped = MedinillaMapping.MapCharger(charger);

        Assert.Empty(mapped.Protocol);
        Assert.Empty(mapped.Alias);
        Assert.Empty(mapped.Location);
        Assert.Empty(mapped.LatestBootNotificationReason);
        Assert.False(mapped.HasStatus);
        Assert.False(mapped.HasErrorCode);
        Assert.Null(mapped.StatusUpdatedAt);
        var mappedConnector = Assert.Single(mapped.Connectors);
        Assert.Empty(mappedConnector.ConnectorType);
        Assert.False(mappedConnector.HasEvseId);
        Assert.False(mappedConnector.HasErrorCode);
    }

    private static ChargerReadModel CreateCharger(ConnectorReadModel connector) => new(
        ClientIdentifier: "station-1",
        Vendor: "Vendor",
        Model: "Model",
        RegistrationStatus: RegistrationStatus.Accepted,
        Connected: true,
        LatestBootNotificationReason: "PowerUp",
        CreatedAt: DateTime.UtcNow,
        ModifiedAt: DateTime.UtcNow,
        AccountId: Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Alias: "Alias",
        Location: "Location",
        Connectors: [connector],
        Protocol: "ocpp1.6");
}
