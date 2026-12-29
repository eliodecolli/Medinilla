using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Services;

public sealed class ChargerProvisioningService(
    MedinillaOcppDbContext context,
    IChargerCredentialNotifier notifier,
    ILogger<ChargerProvisioningService> log) : IChargerProvisioningService, IChargerCredentialRotationService
{
    private const int MaxConcurrencyAttempts = 5;

    public async Task<Guid> CreateAccountAsync(string name, CancellationToken ct = default)
    {
        ValidateIdentity(name, nameof(name));

        if (await context.Set<Account>().AnyAsync(a => a.Name == name, ct))
        {
            throw new DuplicateIdentityException(name);
        }

        var account = new Account
        {
            Id = Guid.NewGuid(),
            Name = name,
        };
        ChargingStationDefaults.ApplyAccountSettings(account);
        context.Add(account);
        await context.SaveChangesAsync(ct);

        return account.Id;
    }

    public async Task<ChargerProvisionedResult> CreateChargerAsync(
        Guid accountId,
        string clientIdentifier,
        byte[] password,
        CancellationToken ct = default)
    {
        ValidateIdentity(clientIdentifier, nameof(clientIdentifier));
        ValidatePassword(password);

        var account = await context.Set<Account>()
            .Include(a => a.Settings)
            .FirstOrDefaultAsync(a => a.Id == accountId, ct)
            ?? throw new AccountNotFoundException(accountId);

        if (await context.Set<ChargingStation>().AnyAsync(s => s.ClientIdentifier == clientIdentifier, ct))
        {
            throw new DuplicateIdentityException(clientIdentifier);
        }

        var station = new ChargingStation
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Account = account,
            ClientIdentifier = clientIdentifier,
            Vendor = string.Empty,
            Model = string.Empty,
            RegistrationStatus = RegistrationStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = null,
        };
        ChargingStationDefaults.Apply(station);

        var credential = ChargerCredentialHasher.Create(password, version: 1);
        var row = new ChargerCredential
        {
            ChargingStationId = station.Id,
            ChargingStation = station,
            Version = credential.Version,
            KeyVersion = credential.EffectiveKeyVersion,
            Revoked = credential.Revoked,
            Salt = credential.Salt,
            Hash = credential.Hash,
            Iterations = credential.Iterations,
        };

        context.Add(station);
        context.Add(row);
        try
        {
            await context.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
        {
            context.ChangeTracker.Clear();
            if (await context.Set<ChargingStation>().AnyAsync(s => s.ClientIdentifier == clientIdentifier, ct))
            {
                throw new DuplicateIdentityException(clientIdentifier, ex);
            }

            throw new ProvisioningConflictException(
                $"Could not create '{clientIdentifier}' because of a concurrent change. Try again.",
                ex);
        }

        var propagated = await NotifyAsync(clientIdentifier, credential, disconnect: false);
        return new ChargerProvisionedResult(station.Id, credential.Version, propagated);
    }

    public async Task<ChargerCredentialChangeResult> SetPasswordAsync(
        string clientIdentifier,
        byte[] password,
        CancellationToken ct = default)
    {
        ValidateIdentity(clientIdentifier, nameof(clientIdentifier));
        ValidatePassword(password);

        var (version, record) = await RetryOnConflictAsync(
            clientIdentifier,
            async station =>
            {
                var row = await context.Set<ChargerCredential>()
                    .FirstOrDefaultAsync(c => c.ChargingStationId == station.Id, ct);
                if (row is null)
                {
                    var created = ChargerCredentialHasher.Create(password, version: 1);
                    row = new ChargerCredential
                    {
                        ChargingStationId = station.Id,
                        ChargingStation = station,
                        Version = created.Version,
                        KeyVersion = created.EffectiveKeyVersion,
                        Revoked = false,
                        Salt = created.Salt,
                        Hash = created.Hash,
                        Iterations = created.Iterations,
                    };
                    context.Add(row);
                    return row;
                }

                var updated = ChargerCredentialHasher.Create(password, version: row.Version + 1);
                row.Version = updated.Version;
                row.KeyVersion = updated.EffectiveKeyVersion;
                row.Revoked = false;
                row.Salt = updated.Salt;
                row.Hash = updated.Hash;
                row.Iterations = updated.Iterations;
                ClearPending(row);
                return row;
            },
            ct);

        var propagated = await NotifyAsync(clientIdentifier, record, disconnect: true);
        return new ChargerCredentialChangeResult(version, propagated);
    }

    public async Task<ChargerCredentialChangeResult> RevokeCredentialAsync(
        string clientIdentifier,
        CancellationToken ct = default)
    {
        ValidateIdentity(clientIdentifier, nameof(clientIdentifier));

        var (version, record) = await RetryOnConflictAsync(
            clientIdentifier,
            async station =>
            {
                var row = await context.Set<ChargerCredential>()
                    .FirstOrDefaultAsync(c => c.ChargingStationId == station.Id, ct);
                if (row is null)
                {
                    row = new ChargerCredential
                    {
                        ChargingStationId = station.Id,
                        ChargingStation = station,
                        Version = 1,
                        KeyVersion = 1,
                        Revoked = true,
                        Salt = [],
                        Hash = [],
                        Iterations = 0,
                    };
                    context.Add(row);
                    return row;
                }

                row.Version += 1;
                row.Revoked = true;
                row.Hash = [];
                ClearPending(row);
                return row;
            },
            ct);

        var propagated = await NotifyAsync(clientIdentifier, record, disconnect: true);
        return new ChargerCredentialChangeResult(version, propagated);
    }

    public async Task<ChargerKeyRotationStartResult> StartRotationAsync(
        string clientIdentifier,
        byte[] newKey,
        string messageId,
        bool replacePending,
        CancellationToken ct = default)
    {
        ValidateIdentity(clientIdentifier, nameof(clientIdentifier));
        ValidateRotationKey(newKey);
        ValidateMessageId(messageId);

        var (version, record) = await RetryOnConflictAsync(
            clientIdentifier,
            async station =>
            {
                var row = await context.Set<ChargerCredential>()
                    .FirstOrDefaultAsync(c => c.ChargingStationId == station.Id, ct);
                if (row is null)
                {
                    row = new ChargerCredential
                    {
                        ChargingStationId = station.Id,
                        ChargingStation = station,
                        Version = 1,
                        KeyVersion = 1,
                        Revoked = false,
                        Salt = [],
                        Hash = [],
                        Iterations = 0,
                    };
                    context.Add(row);
                }
                else
                {
                    if (row.Revoked)
                    {
                        throw new ProvisioningConflictException(
                            $"The credential for '{clientIdentifier}' is revoked.");
                    }

                    if (row.PendingKeyVersion.HasValue && !replacePending)
                    {
                        throw new ProvisioningConflictException(
                            $"A key rotation is already pending for '{clientIdentifier}'. " +
                            "Set replace_pending to replace it.");
                    }
                }

                var pending = ChargerCredentialHasher.Create(newKey, version: row.Version + 1);
                row.Version = pending.Version;
                row.PendingKeyVersion = pending.EffectiveKeyVersion;
                row.PendingSalt = pending.Salt;
                row.PendingHash = pending.Hash;
                row.PendingIterations = pending.Iterations;
                row.PendingMessageId = messageId;
                return row;
            },
            ct);

        var propagated = await NotifyAsync(clientIdentifier, record, disconnect: false);
        return new ChargerKeyRotationStartResult(
            version,
            record.EffectiveKeyVersion,
            propagated);
    }

    public Task<bool> AcceptRotationAsync(
        string clientIdentifier,
        string messageId,
        CancellationToken ct = default) =>
        CompletePendingAsync(
            clientIdentifier,
            row =>
                row.PendingKeyVersion.HasValue
                && string.Equals(row.PendingMessageId, messageId, StringComparison.Ordinal),
            promote: true,
            disconnect: true,
            ct);

    public Task<bool> RejectRotationAsync(
        string clientIdentifier,
        string messageId,
        CancellationToken ct = default) =>
        CompletePendingAsync(
            clientIdentifier,
            row =>
                row.PendingKeyVersion.HasValue
                && string.Equals(row.PendingMessageId, messageId, StringComparison.Ordinal),
            promote: false,
            disconnect: false,
            ct);

    public Task<bool> CancelPendingRotationAsync(
        string clientIdentifier,
        string messageId,
        CancellationToken ct = default) =>
        CompletePendingAsync(
            clientIdentifier,
            row =>
                row.PendingKeyVersion.HasValue
                && string.Equals(row.PendingMessageId, messageId, StringComparison.Ordinal),
            promote: false,
            disconnect: false,
            ct);

    public async Task<bool> PromotePendingKeyAsync(
        string clientIdentifier,
        int keyVersion,
        CancellationToken ct = default)
    {
        ValidateIdentity(clientIdentifier, nameof(clientIdentifier));

        return await CompletePendingAsync(
            clientIdentifier,
            row =>
                row.PendingKeyVersion == keyVersion
                && row.PendingMessageId is not null,
            promote: true,
            disconnect: true,
            ct);
    }

    private async Task<bool> CompletePendingAsync(
        string clientIdentifier,
        Func<ChargerCredential, bool> matches,
        bool promote,
        bool disconnect,
        CancellationToken ct)
    {
        var (applied, _, record) = await RetryOptionalChangeAsync(
            clientIdentifier,
            (_, row) =>
            {
                if (row is null || !matches(row))
                {
                    return (row, false);
                }

                if (promote)
                {
                    row.KeyVersion = row.PendingKeyVersion!.Value;
                    row.Revoked = false;
                    row.Salt = row.PendingSalt ?? [];
                    row.Hash = row.PendingHash ?? [];
                    row.Iterations = row.PendingIterations ?? 0;
                }

                row.Version += 1;
                ClearPending(row);
                return (row, true);
            },
            ct);

        if (applied && record is not null)
        {
            await NotifyAsync(clientIdentifier, record, disconnect);
        }

        return applied;
    }

    private async Task<(int Version, ChargerCredentialRecord Record)> RetryOnConflictAsync(
        string clientIdentifier,
        Func<ChargingStation, Task<ChargerCredential>> change,
        CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            context.ChangeTracker.Clear();
            var station = await context.Set<ChargingStation>()
                .FirstOrDefaultAsync(s => s.ClientIdentifier == clientIdentifier, ct)
                ?? throw new ChargerNotFoundException(clientIdentifier);

            var row = await change(station);
            try
            {
                await context.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                if (attempt >= MaxConcurrencyAttempts)
                {
                    throw new ProvisioningConflictException(
                        $"Could not update the credential for '{clientIdentifier}' after {attempt} attempts.",
                        ex);
                }
                continue;
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                if (attempt >= MaxConcurrencyAttempts)
                {
                    throw new ProvisioningConflictException(
                        $"Could not update the credential for '{clientIdentifier}' after {attempt} attempts.",
                        ex);
                }
                continue;
            }

            return (row.Version, ToRecord(row));
        }
    }

    private async Task<(bool Applied, int Version, ChargerCredentialRecord? Record)> RetryOptionalChangeAsync(
        string clientIdentifier,
        Func<ChargingStation, ChargerCredential?, (ChargerCredential? Row, bool Applied)> change,
        CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            context.ChangeTracker.Clear();
            var station = await context.Set<ChargingStation>()
                .FirstOrDefaultAsync(s => s.ClientIdentifier == clientIdentifier, ct)
                ?? throw new ChargerNotFoundException(clientIdentifier);
            var row = await context.Set<ChargerCredential>()
                .FirstOrDefaultAsync(c => c.ChargingStationId == station.Id, ct);

            var (updated, applied) = change(station, row);
            if (!applied)
            {
                return (false, updated?.Version ?? 0, null);
            }

            try
            {
                await context.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                if (attempt >= MaxConcurrencyAttempts)
                {
                    throw new ProvisioningConflictException(
                        $"Could not update the credential for '{clientIdentifier}' after {attempt} attempts.",
                        ex);
                }
                continue;
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                if (attempt >= MaxConcurrencyAttempts)
                {
                    throw new ProvisioningConflictException(
                        $"Could not update the credential for '{clientIdentifier}' after {attempt} attempts.",
                        ex);
                }
                continue;
            }

            return (true, updated!.Version, ToRecord(updated));
        }
    }

    private async Task<bool> NotifyAsync(
        string clientIdentifier,
        ChargerCredentialRecord record,
        bool disconnect)
    {
        try
        {
            // The change is committed. A caller that hangs up now must not leave the old password in use.
            await notifier.ChangedAsync(clientIdentifier, record, disconnect, CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Failed to propagate the credential change for {ChargerId}.", clientIdentifier);
            return false;
        }
    }

    private static ChargerCredentialRecord ToRecord(ChargerCredential row) =>
        new(
            row.Version,
            row.Revoked,
            row.Salt,
            row.Hash,
            row.Iterations,
            row.KeyVersion > 0 ? row.KeyVersion : row.Version,
            row.PendingKeyVersion,
            row.PendingKeyVersion.HasValue ? row.PendingSalt : null,
            row.PendingKeyVersion.HasValue ? row.PendingHash : null,
            row.PendingKeyVersion.HasValue ? row.PendingIterations : null);

    private static void ClearPending(ChargerCredential row)
    {
        row.PendingKeyVersion = null;
        row.PendingSalt = null;
        row.PendingHash = null;
        row.PendingIterations = null;
        row.PendingMessageId = null;
    }

    private static void ValidateIdentity(string value, string paramName)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > 48
            || value.Any(c => c is ':' or '|' || char.IsControl(c)))
        {
            throw new ArgumentException(
                "Identity must be 1 to 48 characters without ':', '|' or control characters.",
                paramName);
        }
    }

    private static void ValidatePassword(byte[] password)
    {
        if (password is null)
        {
            throw new ArgumentNullException(nameof(password));
        }

        if (password.Length is < 16 or > 40)
        {
            throw new ArgumentException("Password must be between 16 and 40 bytes.", nameof(password));
        }
    }

    private static void ValidateRotationKey(byte[] key)
    {
        if (key is null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        if (key.Length is < 16 or > 40)
        {
            throw new ArgumentException("Key must be between 16 and 40 bytes.", nameof(key));
        }
    }

    private static void ValidateMessageId(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            throw new ArgumentException("Message ID must not be empty.", nameof(messageId));
        }
    }
}
