using Medinilla.Core.Contracts;

namespace Medinilla.Core.Interfaces.Services;

public interface IChargerService
{
    Task<ChargerReadModel> GetByClientIdentifier(string clientIdentifier);

    Task<IReadOnlyList<ChargerReadModel>> ListPaged(int offset, int limit, Guid accountId);
}
