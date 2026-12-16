using Medinilla.Core.Ocpp201.Contracts;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IChargerService
{
    Task<ChargerReadModel> GetByClientIdentifier(string clientIdentifier);

    Task<IReadOnlyList<ChargerReadModel>> ListPaged(int offset, int limit, Guid accountId);
}
