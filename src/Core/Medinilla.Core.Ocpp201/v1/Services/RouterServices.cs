using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataAccess.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.v1.Services;

public class RouterServices(ILogger<RouterServices> logger,
    MedinillaOcppDbContext context) : IRouterServices
{
    public async Task<bool> ValidateChargingStationAvailability(string clientIdentifier)
    {
        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier).ConfigureAwait(false);
            return chargingStation.RegistrationStatus == RegistrationStatus.Accepted;
        }
        catch (AggregateRootNotFoundException)
        {
            logger.LogError("Received message from {ClientIdentifier} but they're not yet bootstrapped!", clientIdentifier);
            return false;
        }
    }
}