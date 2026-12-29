using System.Text.Json;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Medinilla.Simulator.Tests.Fixture;

internal sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
    : MedinillaOcppDbContext(options, [new Ocpp201EntityModelContributor()])
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<AuthorizationDetails>()
            .Property(details => details.AuthBlob)
            .HasConversion(
                blob => blob.RootElement.GetRawText(),
                json => JsonDocument.Parse(json, new JsonDocumentOptions()));
    }
}
