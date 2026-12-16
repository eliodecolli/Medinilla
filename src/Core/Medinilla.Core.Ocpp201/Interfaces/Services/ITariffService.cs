using DbChargingStation = Medinilla.Core.Ocpp201.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface ITariffService
{
    decimal CalculateTotalCosts(float totalValue, DbChargingStation cs, string unit);
}
