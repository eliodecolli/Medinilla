using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp16.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Medinilla.Persistence;

public class MedinillaOcppDbContextFactory : IDesignTimeDbContextFactory<MedinillaOcppDbContext>
{
    public MedinillaOcppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("MEDINILLA_CONNECTION_STRING")
            ?? "Host=localhost;Port=5432;Database=medinilla;Username=medinilla;Password=medinilla";

        var optionsBuilder = new DbContextOptionsBuilder<MedinillaOcppDbContext>();
        optionsBuilder.UseLazyLoadingProxies();
        optionsBuilder.UseNpgsql(connectionString, b => b.MigrationsAssembly("Medinilla.Persistence"));

        return new MedinillaOcppDbContext(
            optionsBuilder.Options,
            [new Ocpp201EntityModelContributor(), new Ocpp16EntityModelContributor()]);
    }
}
