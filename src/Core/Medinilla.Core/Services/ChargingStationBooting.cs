using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Services;

public class ChargingStationBooting(
    MedinillaOcppDbContext context,
    IApplicationEventEmitter eventEmitter,
    BootupEventMapper bootupEventMapper,
    MedinillaCoreOptions options,
    ILogger<ChargingStationBooting> log) : IChargingStationBootingService
{
    private static ChargingStation GetChargingStation(string clientIdentifier, ChargerBoot boot)
    {
        return new ChargingStation()
        {
            ClientIdentifier = clientIdentifier,
            Model = boot.Model,
            Vendor = boot.Vendor,
            LatestBootNotificationReason = boot.Reason,
        };
    }

    public async Task<BootupResult> ProcessBootup(string clientIdentifier, ChargerBoot boot)
    {
        BootupResult bootStatus;
        Guid accountId;
        DateTime bootTimestampUtc;

        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier);
            accountId = chargingStation.AccountId;
            chargingStation.LatestBootNotificationReason = boot.Reason;
            chargingStation.Vendor = boot.Vendor;
            chargingStation.Model = boot.Model;
            chargingStation.RegistrationStatus = RegistrationStatus.Accepted;

            if (chargingStation.ModifiedAt is null)
            {
                bootStatus = BootupResult.FirstBoot;
            }
            else
            {
                bootStatus = BootupResult.Ok;
            }

            chargingStation.ModifiedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
            bootTimestampUtc = chargingStation.ModifiedAt.Value;
        }
        catch (AggregateRootNotFoundException)
        {
            if (string.IsNullOrWhiteSpace(options.AutoRegisterAccountName))
            {
                log.LogWarning(
                    "Rejected BootNotification from unknown charging station {ClientIdentifier}.",
                    clientIdentifier);
                return BootupResult.Rejected;
            }

            var entity = GetChargingStation(clientIdentifier, boot);
            await context.Set<ChargingStation>().AddAsync(entity);

            var account = await context.Set<Account>()
                .Include(c => c.Settings)
                .Where(c => c.Name == options.AutoRegisterAccountName)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);

            if (account is null)
            {
                log.LogError(
                    "Rejected BootNotification from {ClientIdentifier}: auto-registration account '{AccountName}' does not exist.",
                    clientIdentifier,
                    options.AutoRegisterAccountName);
                context.ChangeTracker.Clear();
                return BootupResult.Rejected;
            }

            entity.AccountId = account.Id;
            entity.Account = account;
            accountId = entity.AccountId;
            var bootedAt = DateTime.UtcNow;
            entity.CreatedAt = bootedAt;
            entity.ModifiedAt = bootedAt;
            entity.LatestBootNotificationReason = boot.Reason;
            entity.RegistrationStatus = RegistrationStatus.Accepted;

            ChargingStationDefaults.Apply(entity);
            try
            {
                await context.SaveChangesAsync();
                bootTimestampUtc = entity.ModifiedAt.Value;
                bootStatus = BootupResult.FirstBoot;
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                context.ChangeTracker.Clear();
                var existing = await context.Set<ChargingStation>()
                    .FirstOrDefaultAsync(c => c.ClientIdentifier == clientIdentifier);
                if (existing is null)
                {
                    throw;
                }
                accountId = existing.AccountId;
                existing.LatestBootNotificationReason = boot.Reason;
                existing.Vendor = boot.Vendor;
                existing.Model = boot.Model;
                existing.RegistrationStatus = RegistrationStatus.Accepted;
                bootStatus = existing.ModifiedAt is null ? BootupResult.FirstBoot : BootupResult.Ok;
                existing.ModifiedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();
                bootTimestampUtc = existing.ModifiedAt.Value;
            }
        }

        var completedAtUtc = DateTimeOffset.UtcNow;
        await eventEmitter.TryEmitAsync(
            WebhookEventTypes.ChargerBootup,
            completedAtUtc,
            () => bootupEventMapper.Map(accountId, clientIdentifier, boot, bootTimestampUtc));

        return bootStatus;
    }
}
