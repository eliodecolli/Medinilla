namespace Medinilla.Core.Services;

public interface IChargingStationBootingService
{
    Task<BootupResult> ProcessBootup(string clientIdentifier, ChargerBoot boot);
}
