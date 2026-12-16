using Medinilla.Core.Ocpp201.DataAccess.Interfaces;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;

namespace Medinilla.Core.Ocpp201.DataAccess.Relational.UnitOfWork;

public sealed class EvseUnitOfWork(MedinillaOcppDbContext context)
{
    private readonly IRepository<EvseConnector> _evseConnectorRepository = new GenericRepository<EvseConnector>(context);
    
    public IRepository<EvseConnector> EvseConnectorRepository => _evseConnectorRepository;
}
