using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Medinilla.Core.Ocpp201.v1.Services;

/// <inheritdoc/>
public class UnitOfWorkWrapper(MedinillaOcppDbContext context) : IUnitOfWorkWrapper
{
    public async Task SaveChanges()
    {
        await context.SaveChangesAsync();
    }

    public void DiscardChanges()
    {
        context.ChangeTracker.Clear();
    }
}