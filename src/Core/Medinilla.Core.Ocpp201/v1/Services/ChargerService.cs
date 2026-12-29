using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Contracts;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.ChargerConfig;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Constants;
using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.Ocpp201.v1.Services;

public sealed class ChargerService(
    MedinillaOcppDbContext context,
    IChargerRouteTable routeTable) : IChargerService
{
    private const string ConnectorTypeVariableName = "ConnectorType";

    public async Task<ChargerReadModel> GetByClientIdentifier(string clientIdentifier)
    {
        try
        {
            var station = await context.GetChargingStation(
                clientIdentifier,
                query => WithConnectorDetails(query));
            var connected = await routeTable.GetAsync(clientIdentifier) is not null;

            return MapToReadModel(station, connected);
        }
        catch (AggregateRootNotFoundException exception)
        {
            throw new ChargerNotFoundException(clientIdentifier, exception);
        }
    }

    public async Task<IReadOnlyList<ChargerReadModel>> ListPaged(int offset, int limit, Guid accountId)
    {
        const int defaultLimit = 50;
        const int maxLimit = 200;

        var safeOffset = Math.Max(offset, 0);
        var safeLimit = limit <= 0 ? defaultLimit : Math.Min(limit, maxLimit);

        var stations = await WithConnectorDetails(context.Set<ChargingStation>())
            .Where(c => c.AccountId == accountId)
            .OrderBy(c => c.ClientIdentifier)
            .Skip(safeOffset)
            .Take(safeLimit)
            .ToListAsync();
        var routes = await routeTable.GetManyAsync(stations.Select(c => c.ClientIdentifier));

        return stations
            .Select(station => MapToReadModel(station, routes.ContainsKey(station.ClientIdentifier)))
            .ToList();
    }

    private static IQueryable<ChargingStation> WithConnectorDetails(IQueryable<ChargingStation> query) =>
        query
            .Include(c => c.EvseConnectors)
            .ThenInclude(connector => connector.Components)
            .ThenInclude(component => component.ComponentVariables);

    private static ChargerReadModel MapToReadModel(ChargingStation station, bool connected) => new(
        station.ClientIdentifier,
        station.Vendor,
        station.Model,
        station.RegistrationStatus,
        connected,
        station.LatestBootNotificationReason,
        station.CreatedAt,
        station.ModifiedAt,
        station.AccountId,
        station.Alias,
        station.Location,
        station.EvseConnectors
            .Select(connector => new ConnectorReadModel(
                connector.EvseId,
                connector.ConnectorId,
                connector.ConnectorStatus,
                ResolveConnectorType(connector),
                connector.ModifiedAt))
            .ToList());

    private static string? ResolveConnectorType(EvseConnector connector) =>
        connector.Components
            .Where(component => component.ComponentName == Ocpp201ComponentNames.Connector)
            .SelectMany(component => component.ComponentVariables ?? Enumerable.Empty<ComponentVariable>())
            .Where(variable => variable.Name == ConnectorTypeVariableName && !string.IsNullOrWhiteSpace(variable.Value))
            .Select(variable => variable.Value)
            .FirstOrDefault();
}
