using Medinilla.Core.Ocpp201.Contracts;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Medinilla.Adapters.Grpc.Mapping;

namespace Medinilla.Adapters.Grpc.Tests;

public class ChargerMappingShould
{
    [Fact]
    public void MapTheReadModelToTheProtoResponse()
    {
        var charger = CreateCharger(new ConnectorReadModel(1, 2, "Available", "CCS2", DateTime.UtcNow));

        var mapped = MedinillaMapping.MapCharger(charger);

        Assert.Equal("station-1", mapped.ClientIdentifier);
        Assert.Equal("Model", mapped.Model);
        Assert.Equal("Vendor", mapped.Vendor);
        Assert.Equal("Accepted", mapped.RegistrationStatus);
        Assert.True(mapped.Connected);
        var mappedConnector = Assert.Single(mapped.Connectors);
        Assert.Equal("CCS2", mappedConnector.ConnectorType);
        Assert.Equal(1, mappedConnector.EvseId);
        Assert.Equal(2, mappedConnector.ConnectorId);
        Assert.Equal("Available", mappedConnector.ConnectorStatus);
    }

    [Fact]
    public void LeaveOptionalFieldsEmptyWhenTheReadModelHasNone()
    {
        var charger = CreateCharger(new ConnectorReadModel(1, 1, "Available", null, DateTime.UtcNow)) with
        {
            Alias = null,
            Location = null,
        };

        var mapped = MedinillaMapping.MapCharger(charger);

        Assert.Empty(mapped.Alias);
        Assert.Empty(mapped.Location);
        Assert.Empty(Assert.Single(mapped.Connectors).ConnectorType);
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
        Connectors: [connector]);
}
