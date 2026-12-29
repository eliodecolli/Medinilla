using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Medinilla.Core.DataAccess.Relational;

public sealed class ContributorModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime)
    {
        var contributors = context is MedinillaOcppDbContext medinilla
            ? string.Join("|", medinilla.ModelContributors
                .Select(contributor => contributor.GetType().AssemblyQualifiedName)
                .Where(name => name is not null)
                .Distinct()
                .OrderBy(name => name, StringComparer.Ordinal))
            : string.Empty;

        return (context.GetType(), contributors, designTime);
    }
}
