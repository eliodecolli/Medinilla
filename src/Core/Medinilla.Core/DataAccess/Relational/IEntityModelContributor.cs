using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.DataAccess.Relational;

public interface IEntityModelContributor
{
    void Configure(ModelBuilder modelBuilder);
}
