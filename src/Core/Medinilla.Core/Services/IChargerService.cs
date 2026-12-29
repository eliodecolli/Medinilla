namespace Medinilla.Core.Services;

public interface IChargerService
{
    Task<ChargerReadModel> GetByClientIdentifier(string clientIdentifier);

    Task<IReadOnlyList<ChargerReadModel>> ListPaged(int offset, int limit, Guid accountId);
}
