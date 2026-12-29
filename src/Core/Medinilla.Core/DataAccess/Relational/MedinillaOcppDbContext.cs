using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Audit;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Medinilla.Core.DataAccess.Relational;

public class MedinillaOcppDbContext(
    DbContextOptions<MedinillaOcppDbContext> options,
    IEnumerable<IEntityModelContributor> contributors) : DbContext(options)
{
    internal IReadOnlyList<IEntityModelContributor> ModelContributors { get; } = contributors.ToList();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, ContributorModelCacheKeyFactory>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Account>().ToTable("core_account");
        modelBuilder.Entity<AccountSettings>().ToTable("core_account_settings");
        modelBuilder.Entity<ChargingStation>().ToTable("core_charging_station");
        modelBuilder.Entity<ChargerCredential>().ToTable("core_charger_credential");
        modelBuilder.Entity<EvseConnector>().ToTable("core_evse_connector");
        modelBuilder.Entity<Tariff>().ToTable("core_tariff");
        modelBuilder.Entity<IdToken>().ToTable("core_id_token");
        modelBuilder.Entity<AuthorizationDetails>().ToTable("core_auth_details");
        modelBuilder.Entity<AuthorizationUser>().ToTable("core_auth_user");

        modelBuilder.Entity<IdToken>().HasIndex(c => new { c.ChargingStationId, c.NormalizedToken });

        modelBuilder.Entity<ChargingStation>().HasIndex(c => c.ClientIdentifier).IsUnique();
        modelBuilder.Entity<ChargerCredential>().HasKey(c => c.ChargingStationId);
        modelBuilder.Entity<ChargerCredential>().Property(c => c.Version).IsConcurrencyToken();
        modelBuilder.Entity<ChargerCredential>().HasOne(c => c.ChargingStation)
            .WithOne()
            .HasForeignKey<ChargerCredential>(c => c.ChargingStationId);
        modelBuilder.Entity<ChargingStation>().Property(c => c.RegistrationStatus)
            .HasConversion<string>();
        modelBuilder.Entity<ChargingStation>().Property(c => c.Status)
            .HasConversion<string>();
        modelBuilder.Entity<EvseConnector>().Property(c => c.ConnectorStatus)
            .HasConversion<string>();

        modelBuilder.Entity<Account>().HasMany(c => c.ChargingStations)
            .WithOne(c => c.Account)
            .HasForeignKey(c => c.AccountId);
        modelBuilder.Entity<AccountSettings>().HasKey(c => c.AccountId);
        modelBuilder.Entity<AccountSettings>().HasOne(c => c.Account)
            .WithOne(c => c.Settings)
            .HasForeignKey<AccountSettings>(c => c.AccountId);

        modelBuilder.Entity<ChargingStation>().HasMany(c => c.EvseConnectors)
            .WithOne(c => c.ChargingStation)
            .HasForeignKey(c => c.ChargingStationId);

        modelBuilder.Entity<ChargingStation>().HasMany(c => c.Tariffs)
            .WithOne(c => c.ChargingStation)
            .HasForeignKey(c => c.ChargingStationId);

        modelBuilder.Entity<ChargingStation>().HasOne(c => c.AuthorizationDetails)
            .WithOne(c => c.ChargingStation)
            .HasForeignKey<AuthorizationDetails>(c => c.ChargingStationId);

        modelBuilder.Entity<IdToken>().HasOne(c => c.ChargingStation)
            .WithMany(c => c.IdTokens)
            .HasForeignKey(c => c.ChargingStationId);

        modelBuilder.Entity<IdToken>().HasOne(c => c.User)
            .WithMany(c => c.Tokens)
            .HasForeignKey(c => c.AuthorizationUserId);

        modelBuilder.Entity<IdToken>().Property(c => c.Blocked)
            .HasDefaultValue(false);
        modelBuilder.Entity<IdToken>().Property(c => c.IdType)
            .HasConversion<string>();

        modelBuilder.Entity<AuthorizationUser>().HasOne(c => c.ChargingStation)
            .WithMany(c => c.AuthorizationUsers)
            .HasForeignKey(c => c.ChargingStationId);

        modelBuilder.Entity<CommandExecution>().ToTable("core_command_executions");
        modelBuilder.Entity<CommandExecution>().HasIndex(ce => ce.MessageId);

        foreach (var contributor in ModelContributors)
        {
            contributor.Configure(modelBuilder);
        }
    }

    public async Task<ChargingStation> GetChargingStation(
        string clientIdentifier,
        Func<IQueryable<ChargingStation>, IQueryable<ChargingStation>>? include = null)
    {
        var query = include is null
            ? Set<ChargingStation>()
            : include(Set<ChargingStation>());

        var result = await query
            .FirstOrDefaultAsync(c => c.ClientIdentifier == clientIdentifier)
            .ConfigureAwait(false);

        if (result is null)
            throw new AggregateRootNotFoundException($"Cannot find charging station for client {clientIdentifier}");

        return result;
    }
}
