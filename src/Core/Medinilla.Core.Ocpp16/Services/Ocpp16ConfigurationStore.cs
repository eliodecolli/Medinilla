using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.Configuration;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Services;

public sealed class Ocpp16ConfigurationStore(
    ILogger<Ocpp16ConfigurationStore> log,
    MedinillaOcppDbContext context,
    ConflictRetry conflictRetry,
    TimeProvider timeProvider) : IOcpp16ConfigurationStore
{
    private static readonly string AuthorizationKeyNormalized =
        ConfigurationKeyNames.NormalizeKey(ConfigurationKeyNames.AuthorizationKey);

    public Task StorePendingChangeAsync(
        string clientIdentifier,
        string messageId,
        string key,
        string value) =>
        conflictRetry.RunAsync(async () =>
        {
            var station = await context.GetChargingStation(clientIdentifier);
            var now = Now();
            var cutoff = now.AddDays(-1);
            var expired = await context.Set<PendingConfigurationChange>()
                .Where(change => change.CreatedAt < cutoff)
                .ToListAsync();
            context.Set<PendingConfigurationChange>().RemoveRange(expired);
            context.Set<PendingConfigurationChange>().Add(new PendingConfigurationChange
            {
                Id = Guid.NewGuid(),
                ChargingStationId = station.Id,
                MessageId = messageId,
                Key = key,
                Value = value,
                CreatedAt = now,
            });
            return true;
        });

    public Task RemovePendingChangeAsync(string clientIdentifier, string messageId) =>
        conflictRetry.RunAsync(async () =>
        {
            var pending = await context.Set<PendingConfigurationChange>()
                .Where(change =>
                    change.MessageId == messageId &&
                    change.ChargingStation.ClientIdentifier == clientIdentifier)
                .ToListAsync();
            context.Set<PendingConfigurationChange>().RemoveRange(pending);
            return true;
        });

    public Task<ConfigurationReplySummary> ApplyGetConfigurationReplyAsync(
        string clientIdentifier,
        GetConfigurationResponse response) =>
        conflictRetry.RunAsync(async () =>
        {
            var reported = SelectReportedKeys(clientIdentifier, response.ConfigurationKey);
            var unknown = SelectUnknownKeys(response.UnknownKey);
            var station = await context.GetChargingStation(clientIdentifier);
            var existing = await context.Set<StoredConfigurationKey>()
                .Where(key => key.ChargingStationId == station.Id)
                .ToListAsync();
            var byNormalizedKey = new Dictionary<string, StoredConfigurationKey>(StringComparer.Ordinal);
            foreach (var stored in existing)
            {
                byNormalizedKey[stored.NormalizedKey] = stored;
            }

            var now = Now();
            var storedKeys = new List<string>();
            foreach (var (normalized, reportedKey) in reported)
            {
                if (byNormalizedKey.TryGetValue(normalized, out var stored))
                {
                    stored.Key = reportedKey.Key!;
                    stored.Value = reportedKey.Value;
                    stored.ReadOnly = reportedKey.ReadOnly;
                    stored.UpdatedAt = now;
                }
                else
                {
                    stored = new StoredConfigurationKey
                    {
                        Id = Guid.NewGuid(),
                        ChargingStationId = station.Id,
                        Key = reportedKey.Key!,
                        Value = reportedKey.Value,
                        ReadOnly = reportedKey.ReadOnly,
                        RebootRequired = false,
                        UpdatedAt = now,
                    };
                    context.Set<StoredConfigurationKey>().Add(stored);
                    byNormalizedKey[normalized] = stored;
                }
                storedKeys.Add(reportedKey.Key!);
            }

            var removedKeys = new List<string>();
            foreach (var normalized in unknown)
            {
                if (reported.ContainsKey(normalized))
                {
                    continue;
                }
                if (byNormalizedKey.TryGetValue(normalized, out var stored))
                {
                    context.Set<StoredConfigurationKey>().Remove(stored);
                    byNormalizedKey.Remove(normalized);
                    removedKeys.Add(stored.Key);
                }
            }

            return new ConfigurationReplySummary(storedKeys, removedKeys);
        });

    public Task<ConfigurationChangeReplyResult> ApplyChangeConfigurationReplyAsync(
        string clientIdentifier,
        string messageId,
        ChangeConfigurationStatusEnum status) =>
        conflictRetry.RunAsync(async () =>
        {
            var pending = await context.Set<PendingConfigurationChange>()
                .FirstOrDefaultAsync(change =>
                    change.MessageId == messageId &&
                    change.ChargingStation.ClientIdentifier == clientIdentifier);
            if (pending is null)
            {
                return new ConfigurationChangeReplyResult(null, PendingFound: false);
            }

            var key = pending.Key;
            var value = pending.Value;
            var shouldStore = status is
                ChangeConfigurationStatusEnum.Accepted or ChangeConfigurationStatusEnum.RebootRequired;
            if (shouldStore &&
                !string.IsNullOrWhiteSpace(key) &&
                !ConfigurationKeyNames.IsAuthorizationKey(key) &&
                key.Length <= ConfigurationKeyNames.MaxKeyLength &&
                value.Length <= ConfigurationKeyNames.MaxValueLength)
            {
                var station = await context.GetChargingStation(clientIdentifier);
                var normalized = ConfigurationKeyNames.NormalizeKey(key);
                var stored = await context.Set<StoredConfigurationKey>()
                    .FirstOrDefaultAsync(candidate =>
                        candidate.ChargingStationId == station.Id &&
                        candidate.NormalizedKey == normalized);
                var now = Now();
                var rebootRequired = status == ChangeConfigurationStatusEnum.RebootRequired;
                if (stored is null)
                {
                    context.Set<StoredConfigurationKey>().Add(new StoredConfigurationKey
                    {
                        Id = Guid.NewGuid(),
                        ChargingStationId = station.Id,
                        Key = key,
                        Value = value,
                        ReadOnly = false,
                        RebootRequired = rebootRequired,
                        UpdatedAt = now,
                    });
                }
                else
                {
                    stored.Value = value;
                    stored.RebootRequired = rebootRequired;
                    stored.UpdatedAt = now;
                }
            }

            context.Set<PendingConfigurationChange>().Remove(pending);
            return new ConfigurationChangeReplyResult(key, PendingFound: true);
        });

    public Task ClearRebootRequiredAsync(string clientIdentifier) =>
        conflictRetry.RunAsync(async () =>
        {
            var waiting = await context.Set<StoredConfigurationKey>()
                .Where(key =>
                    key.RebootRequired &&
                    key.ChargingStation.ClientIdentifier == clientIdentifier)
                .ToListAsync();
            foreach (var key in waiting)
            {
                key.RebootRequired = false;
            }
            return true;
        });

    public async Task<IReadOnlyList<StoredConfigurationEntry>> ListStoredConfigurationAsync(
        string clientIdentifier)
    {
        var rows = await context.Set<StoredConfigurationKey>()
            .AsNoTracking()
            .Where(key =>
                key.ChargingStation.ClientIdentifier == clientIdentifier &&
                key.NormalizedKey != AuthorizationKeyNormalized)
            .OrderBy(key => key.NormalizedKey)
            .Select(key => new
            {
                key.Key,
                key.Value,
                key.ReadOnly,
                key.RebootRequired,
                key.UpdatedAt,
            })
            .ToListAsync();

        return rows
            .Where(row => !ConfigurationKeyNames.IsAuthorizationKey(row.Key))
            .Select(row => new StoredConfigurationEntry(
                row.Key,
                row.Value,
                row.ReadOnly,
                row.RebootRequired,
                row.UpdatedAt))
            .ToList();
    }

    private Dictionary<string, ConfigurationKey> SelectReportedKeys(
        string clientIdentifier,
        IEnumerable<ConfigurationKey>? configurationKeys)
    {
        var reported = new Dictionary<string, ConfigurationKey>(StringComparer.Ordinal);
        if (configurationKeys is null)
        {
            return reported;
        }

        foreach (var reportedKey in configurationKeys)
        {
            if (reportedKey is null || string.IsNullOrWhiteSpace(reportedKey.Key))
            {
                log.LogWarning(
                    "[{ci}]: Ignoring reported configuration key without a name.",
                    clientIdentifier);
                continue;
            }

            if (ConfigurationKeyNames.IsAuthorizationKey(reportedKey.Key))
            {
                // Never store, log or return the AuthorizationKey value reported by a charger.
                log.LogInformation(
                    "[{ci}]: Ignoring reported {key}.",
                    clientIdentifier,
                    ConfigurationKeyNames.AuthorizationKey);
                continue;
            }

            if (reportedKey.Key.Length > ConfigurationKeyNames.MaxKeyLength)
            {
                log.LogWarning(
                    "[{ci}]: Ignoring reported configuration key longer than {max} characters.",
                    clientIdentifier,
                    ConfigurationKeyNames.MaxKeyLength);
                continue;
            }

            if (reportedKey.Value is not null &&
                reportedKey.Value.Length > ConfigurationKeyNames.MaxValueLength)
            {
                log.LogWarning(
                    "[{ci}]: Ignoring reported configuration key {key} with a value longer than {max} characters.",
                    clientIdentifier,
                    reportedKey.Key,
                    ConfigurationKeyNames.MaxValueLength);
                continue;
            }

            reported[ConfigurationKeyNames.NormalizeKey(reportedKey.Key)] = reportedKey;
        }

        return reported;
    }

    private static HashSet<string> SelectUnknownKeys(IEnumerable<string>? unknownKeys)
    {
        var unknown = new HashSet<string>(StringComparer.Ordinal);
        if (unknownKeys is null)
        {
            return unknown;
        }

        foreach (var key in unknownKeys)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length > ConfigurationKeyNames.MaxKeyLength)
            {
                continue;
            }
            unknown.Add(ConfigurationKeyNames.NormalizeKey(key));
        }
        return unknown;
    }

    private DateTime Now() =>
        TimestampPrecision.TruncateToMicroseconds(timeProvider.GetUtcNow().UtcDateTime);
}
