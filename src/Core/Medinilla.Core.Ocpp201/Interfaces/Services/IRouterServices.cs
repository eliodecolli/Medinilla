namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IRouterServices
{
    Task<bool> ValidateChargingStationAvailability(string clientIdentifier);
}