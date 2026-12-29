using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Ocpp16.DataAccess.Relational.Models;
using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.Ocpp16.DataAccess.Relational;

public sealed class Ocpp16EntityModelContributor : IEntityModelContributor
{
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StoredConfigurationKey>()
            .ToTable("core_ocpp16_configuration_keys");
        modelBuilder.Entity<StoredConfigurationKey>()
            .HasIndex(key => new { key.ChargingStationId, key.NormalizedKey })
            .IsUnique();
        modelBuilder.Entity<StoredConfigurationKey>()
            .HasOne(key => key.ChargingStation)
            .WithMany()
            .HasForeignKey(key => key.ChargingStationId);

        modelBuilder.Entity<PendingConfigurationChange>()
            .ToTable("core_ocpp16_pending_configuration_changes");
        modelBuilder.Entity<PendingConfigurationChange>()
            .HasIndex(change => change.MessageId);
        modelBuilder.Entity<PendingConfigurationChange>()
            .HasIndex(change => change.CreatedAt);
        modelBuilder.Entity<PendingConfigurationChange>()
            .HasOne(change => change.ChargingStation)
            .WithMany()
            .HasForeignKey(change => change.ChargingStationId);
    }
}
