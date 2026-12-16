using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IChargingStationBootingService
{
    Task<BootupResult> ProcessBootup(string clientIdentifier, BootNotificationRequest request);

    Task DisconnectClient(string clientIdentifier);
}