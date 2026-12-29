using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.Services;

public sealed class ChargerService(
    MedinillaOcppDbContext context,
    IChargerRouteTable routeTable) : IChargerService
{
    public async Task<ChargerReadModel> GetByClientIdentifier(string clientIdentifier)
    {
        try
        {
            var station = await context.GetChargingStation(
                clientIdentifier,
                query => WithConnectorDetails(query));
            var route = await routeTable.GetAsync(clientIdentifier);

            return MapToReadModel(station, route);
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
            .Select(station => MapToReadModel(
                station,
                routes.TryGetValue(station.ClientIdentifier, out var route) ? route : null))
            .ToList();
    }

    private static IQueryable<ChargingStation> WithConnectorDetails(IQueryable<ChargingStation> query) =>
        query.Include(c => c.EvseConnectors);

    private static ChargerReadModel MapToReadModel(ChargingStation station, ChargerRoute? route) => new(
        station.ClientIdentifier,
        station.Vendor,
        station.Model,
        station.RegistrationStatus,
        route is not null,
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
                connector.ConnectorType,
                connector.ModifiedAt,
                connector.ErrorCode,
                connector.VendorErrorCode,
                connector.VendorId,
                connector.Info))
            .ToList(),
        station.Status,
        station.ErrorCode,
        station.VendorErrorCode,
        station.VendorId,
        station.Info,
        station.StatusUpdatedAt,
        route?.Protocol);
}
