namespace Medinilla.Core.Services;

public interface IRouterServices
{
    Task<bool> ValidateChargingStationAvailability(string clientIdentifier);
}
