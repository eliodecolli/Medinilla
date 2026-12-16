using Medinilla.Core.Ocpp201.Events;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.Logic.Configuration;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Ocpp201.DataAccess.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.DataAccess.Relational.UnitOfWork;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.Ocpp201.v1.Services;

public class ChargingStationBooting(
    MedinillaOcppDbContext context,
    IApplicationEventEmitter eventEmitter,
    BootupEventMapper bootupEventMapper,
    ILogger<ChargingStationBooting> log) : IChargingStationBootingService
{
    private string GetBootupReason(BootNotificationRequest request)
    {
        return Enum.GetName(request.Reason) ?? "UnkownReason";
    }
    
    private ChargingStation GetChargingStation(string clientIdentifier, BootNotificationRequest request)
    {
        return new ChargingStation()
        {
            ClientIdentifier = clientIdentifier,
            Model = request.ChargingStation.Model,
            Vendor = request.ChargingStation.VendorName,
            LatestBootNotificationReason = GetBootupReason(request),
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

    public async Task<BootupResult> ProcessBootup(string clientIdentifier, BootNotificationRequest request)
    {
        var bootStatus = BootupResult.Ok;
        Guid accountId;
        DateTime bootTimestampUtc;
        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier);
            accountId = chargingStation.AccountId;
            chargingStation.LatestBootNotificationReason = GetBootupReason(request);
            chargingStation.Booted = true;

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
            var entity = GetChargingStation(clientIdentifier, request);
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
            entity.LatestBootNotificationReason = GetBootupReason(request);
            entity.Booted = true;

            await TryBootstrapChargingStatation(entity);
            await context.SaveChangesAsync();
            bootTimestampUtc = entity.ModifiedAt.Value;

            bootStatus = BootupResult.FirstBoot;
        }

        var completedAtUtc = DateTimeOffset.UtcNow;
        await eventEmitter.TryEmitAsync(
            WebhookEventTypes.ChargerBootup,
            completedAtUtc,
            () => bootupEventMapper.Map(accountId, clientIdentifier, request, bootTimestampUtc));

        return bootStatus;
    }

    public async Task DisconnectClient(string clientIdentifier)
    {
        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier);
            chargingStation.Booted = false;
            await context.SaveChangesAsync();
        }
        catch (AggregateRootNotFoundException)
        {
            // A charger that never booted has nothing to un-boot.
        }
    }
}