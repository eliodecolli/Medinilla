using DbChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Services;

public interface ITariffService
{
    decimal CalculateTotalCosts(float totalValue, DbChargingStation cs, string unit);
}
