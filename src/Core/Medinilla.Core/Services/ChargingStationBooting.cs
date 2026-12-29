using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Medinilla.Core.Services;

public class ChargingStationBooting(
    MedinillaOcppDbContext context,
    IApplicationEventEmitter eventEmitter,
    BootupEventMapper bootupEventMapper,
    ILogger<ChargingStationBooting> log) : IChargingStationBootingService
{
    private static string GetBootupReason(ChargerBoot boot)
    {
        return string.IsNullOrEmpty(boot.Reason) ? "UnkownReason" : boot.Reason;
    }

    private static ChargingStation GetChargingStation(string clientIdentifier, ChargerBoot boot)
    {
        return new ChargingStation()
        {
            ClientIdentifier = clientIdentifier,
            Model = boot.Model,
            Vendor = boot.Vendor,
            LatestBootNotificationReason = GetBootupReason(boot),
        };
    }

    private async Task TryBootstrapChargingStatation(ChargingStation chargingStation)
    {
        var medinillaSettings = CentralConfig.GetMedinillaConfiguration();

        chargingStation.Account.Settings ??= new AccountSettings
        {
            AccountId = chargingStation.AccountId,
            Account = chargingStation.Account,
            AllowedMeasurands = medinillaSettings.DefaultAllowedMeasurands,
        };

        if (chargingStation.Tariffs.Count == 0)
        {
            // get default unit price
            var defaultUnit = medinillaSettings.DefaultUnit;

            chargingStation.Tariffs.Add(new Tariff()
            {
                Id = Guid.NewGuid(),
                UnitName = defaultUnit.Name,
                UnitPrice = (decimal)defaultUnit.Price,
            });
        }

        if (chargingStation.AuthorizationDetails is null)
        {
            chargingStation.AuthorizationDetails = new AuthorizationDetails()
            {
                AuthBlob = JsonDocument.Parse(medinillaSettings.DefaultAuthDetails ?? "{}"),
            };
        }

        if (chargingStation.IdTokens.Count == 0 && medinillaSettings.UseDefaultUser)
        {
            var defaultUser = medinillaSettings.DefaultUser;
            var entityUser = new AuthorizationUser()
            {
                ActiveCredit = (decimal)defaultUser.ActiveCredit,
                DisplayName = defaultUser.DisplayName,
                IsActive = true
            };
            chargingStation.AuthorizationUsers.Add(entityUser);

            chargingStation.IdTokens.Add(new IdToken()
            {
                User = entityUser,
                Token = defaultUser.Token,
                CreatedDate = DateTime.UtcNow,
                ExpiryDate = DateTime.UtcNow.AddDays(100000),
                IdType = IdTokenType.ISO14443
            });
        }
    }

    public async Task<BootupResult> ProcessBootup(string clientIdentifier, ChargerBoot boot)
    {
        var bootStatus = BootupResult.Ok;
        Guid accountId;
        DateTime bootTimestampUtc;
        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier);
            accountId = chargingStation.AccountId;
            chargingStation.LatestBootNotificationReason = GetBootupReason(boot);
            chargingStation.RegistrationStatus = RegistrationStatus.Accepted;

            if (chargingStation.ModifiedAt is null)
            {
                bootStatus = BootupResult.FirstBoot;
            }

            chargingStation.ModifiedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
            bootTimestampUtc = chargingStation.ModifiedAt.Value;
        }
        catch (AggregateRootNotFoundException)
        {
            var entity = GetChargingStation(clientIdentifier, boot);
            await context.Set<ChargingStation>().AddAsync(entity);

            var account = await context.Set<Account>()
                .Include(c => c.Settings)
                .Where(c => c.Name == "MedinillaTest-Core")
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);

            // let account throw here agin if it's not found
            // this logic will be replaced in https://github.com/eliodecolli/Medinilla/issues/24
            entity.AccountId = account!.Id;
            entity.Account = account;
            accountId = entity.AccountId;
            var bootedAt = DateTime.UtcNow;
            entity.CreatedAt = bootedAt;
            entity.ModifiedAt = bootedAt;
            entity.LatestBootNotificationReason = GetBootupReason(boot);
            entity.RegistrationStatus = RegistrationStatus.Accepted;

            await TryBootstrapChargingStatation(entity);
            await context.SaveChangesAsync();
            bootTimestampUtc = entity.ModifiedAt.Value;

            bootStatus = BootupResult.FirstBoot;
        }

        var completedAtUtc = DateTimeOffset.UtcNow;
        await eventEmitter.TryEmitAsync(
            WebhookEventTypes.ChargerBootup,
            completedAtUtc,
            () => bootupEventMapper.Map(accountId, clientIdentifier, boot, bootTimestampUtc));

        return bootStatus;
    }
}
