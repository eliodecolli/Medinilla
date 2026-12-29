using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.Interfaces.Services;

public interface IOcpp16ConfigurationOperations
{
    Task GetConfigurationAsync(string clientIdentifier, IReadOnlyList<string>? keys, string messageId);

    Task ChangeConfigurationAsync(string clientIdentifier, string key, string value, string messageId);

    Task UnlockConnectorAsync(string clientIdentifier, int connectorId, string messageId);

    Task ChangeAvailabilityAsync(
        string clientIdentifier,
        int connectorId,
        AvailabilityTypeEnum type,
        string messageId);

    Task ClearCacheAsync(string clientIdentifier, string messageId);

    Task RotateAuthorizationKeyAsync(string clientIdentifier, bool replacePending, string messageId);

    Task<IReadOnlyList<StoredConfigurationEntry>> ListStoredConfigurationAsync(string clientIdentifier);
}
