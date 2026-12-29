namespace Medinilla.Core.Services;

public interface IStatusNotificationService
{
    Task ProcessNotification(string clientIdentifier, ConnectorStatusReport report);
}
