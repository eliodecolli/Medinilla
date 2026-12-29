using Medinilla.Core.Configuration;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using System.Text.Json;

namespace Medinilla.Core.Services;

internal static class ChargingStationDefaults
{
    public static void ApplyAccountSettings(Account account)
    {
        account.Settings ??= new AccountSettings
        {
            AccountId = account.Id,
            Account = account,
            AllowedMeasurands = CentralConfig.GetMedinillaConfiguration().DefaultAllowedMeasurands,
        };
    }

    public static void Apply(ChargingStation chargingStation)
    {
        var medinillaSettings = CentralConfig.GetMedinillaConfiguration();

        ApplyAccountSettings(chargingStation.Account);

        if (chargingStation.Tariffs.Count == 0)
        {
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
}
