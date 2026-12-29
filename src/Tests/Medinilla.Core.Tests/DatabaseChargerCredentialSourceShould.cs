using System.Text;
using Medinilla.Core.Abstractions.Security;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Core.Tests;

public class DatabaseChargerCredentialSourceShould
{
    [Fact]
    public async Task ReturnTheStoredRecordByClientIdentifierAndUnknownOtherwise()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TestDbContext(options);
        var accountId = Guid.NewGuid();
        var stationId = Guid.NewGuid();
        var password = Encoding.UTF8.GetBytes("0123456789abcdef");
        var hash = ChargerCredentialHasher.Create(password, version: 7);
        context.Add(new Account { Id = accountId, Name = "Account" });
        context.Add(new ChargingStation
        {
            Id = stationId,
            AccountId = accountId,
            ClientIdentifier = "station-1",
            Vendor = string.Empty,
            Model = string.Empty,
            CreatedAt = DateTime.UtcNow,
        });
        context.Add(new ChargerCredential
        {
            ChargingStationId = stationId,
            Version = hash.Version,
            Revoked = hash.Revoked,
            Salt = hash.Salt,
            Hash = hash.Hash,
            Iterations = hash.Iterations,
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var source = new DatabaseChargerCredentialSource(
            context,
            NullLogger<DatabaseChargerCredentialSource>.Instance);

        var found = await source.GetAsync("station-1", refresh: false, CancellationToken.None);
        Assert.Equal(ChargerCredentialLookupStatus.Found, found.Status);
        Assert.NotNull(found.Record);
        Assert.Equal(7, found.Record.Version);
        Assert.True(ChargerCredentialHasher.Verify(found.Record, password));

        var unknown = await source.GetAsync("other-station", refresh: true, CancellationToken.None);
        Assert.Equal(ChargerCredentialLookupStatus.Unknown, unknown.Status);
        Assert.Null(unknown.Record);
    }

    [Fact]
    public async Task ReportUnavailableWhenTheDatabaseReadFails()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var context = new TestDbContext(options);
        context.Dispose();
        var source = new DatabaseChargerCredentialSource(
            context,
            NullLogger<DatabaseChargerCredentialSource>.Instance);

        var result = await source.GetAsync("station-1", refresh: false, CancellationToken.None);

        Assert.Equal(ChargerCredentialLookupStatus.Unavailable, result.Status);
        Assert.Null(result.Record);
    }

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }
}
