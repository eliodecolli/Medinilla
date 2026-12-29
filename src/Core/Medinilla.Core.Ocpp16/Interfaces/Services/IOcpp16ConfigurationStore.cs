using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.Interfaces.Services;

public sealed record StoredConfigurationEntry(
    string Key,
    string? Value,
    bool ReadOnly,
    bool RebootRequired,
    DateTime UpdatedAt);

public sealed record ConfigurationReplySummary(
    IReadOnlyList<string> StoredKeys,
    IReadOnlyList<string> RemovedKeys);

public sealed record ConfigurationChangeReplyResult(
    string? Key,
    bool PendingFound);

public interface IOcpp16ConfigurationStore
{
    Task StorePendingChangeAsync(string clientIdentifier, string messageId, string key, string value);

    Task RemovePendingChangeAsync(string clientIdentifier, string messageId);

    Task<ConfigurationReplySummary> ApplyGetConfigurationReplyAsync(
        string clientIdentifier,
        GetConfigurationResponse response);

    Task<ConfigurationChangeReplyResult> ApplyChangeConfigurationReplyAsync(
        string clientIdentifier,
        string messageId,
        ChangeConfigurationStatusEnum status);

    Task ClearRebootRequiredAsync(string clientIdentifier);

    Task<IReadOnlyList<StoredConfigurationEntry>> ListStoredConfigurationAsync(string clientIdentifier);
}
