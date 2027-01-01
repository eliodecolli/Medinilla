using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IConsumptionService
{
    Task<decimal?> TryComputeConsumption(IEnumerable<TransactionSample> samples);
}
