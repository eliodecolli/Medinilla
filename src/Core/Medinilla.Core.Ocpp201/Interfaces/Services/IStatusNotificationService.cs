using Medinilla.Core.Ocpp201.DataTypes.Contracts;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IStatusNotificationService
{
    Task ProcessNotification(string clientIdentifier, StatusNotificationRequest request);
}
