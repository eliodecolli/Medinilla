using System.Text.Json;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp16.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace Medinilla.Simulator.Tests.Fixture;

internal sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
    : MedinillaOcppDbContext(options, [new Ocpp201EntityModelContributor(), new Ocpp16EntityModelContributor()])
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<AuthorizationDetails>()
            .Property(details => details.AuthBlob)
            .HasConversion(
                blob => blob.RootElement.GetRawText(),
                json => JsonDocument.Parse(json, new JsonDocumentOptions()));
        modelBuilder.Entity<Transaction>()
            .Property(transaction => transaction.Number)
            .HasValueGenerator<SequentialNumberGenerator>();
        modelBuilder.Entity<Medinilla.Core.Ocpp16.DataAccess.Relational.Models.Ocpp16Transaction>()
            .Property(transaction => transaction.Number)
            .HasValueGenerator<SequentialNumberGenerator>();
    }

    private sealed class SequentialNumberGenerator : ValueGenerator<int>
    {
        private static int _next;

        public override bool GeneratesTemporaryValues => false;

        public override int Next(EntityEntry entry) => Interlocked.Increment(ref _next);
    }
}
