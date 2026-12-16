using Medinilla.Core.Ocpp201.DataTypes.Contracts;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface ISecurityEventNotificationService
{
    Task ProcessNotification(string clientIdentifier, SecurityEventNotificationRequest request);
}
