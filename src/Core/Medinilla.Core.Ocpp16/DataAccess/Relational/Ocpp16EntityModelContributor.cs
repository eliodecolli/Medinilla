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

        modelBuilder.Entity<Ocpp16Transaction>().ToTable("core_ocpp16_transactions");
        modelBuilder.Entity<Ocpp16Transaction>().Property(t => t.Number)
            .ValueGeneratedOnAdd()
            .UseIdentityByDefaultColumn();
        modelBuilder.Entity<Ocpp16Transaction>().HasIndex(t => t.Number).IsUnique();
        modelBuilder.Entity<Ocpp16Transaction>().HasIndex(t => new { t.ChargingStationId, t.StartKey }).IsUnique();
        modelBuilder.Entity<Ocpp16Transaction>().HasIndex(t => new { t.ChargingStationId, t.StopKey }).IsUnique();
        modelBuilder.Entity<Ocpp16Transaction>().Property(t => t.StopReason).HasConversion<string>();
        modelBuilder.Entity<Ocpp16Transaction>().Property(t => t.ReviewReason).HasConversion<string>();
        modelBuilder.Entity<Ocpp16Transaction>().Property(t => t.Version).IsConcurrencyToken();
        modelBuilder.Entity<Ocpp16Transaction>().HasOne(t => t.ChargingStation)
            .WithMany()
            .HasForeignKey(t => t.ChargingStationId);
        modelBuilder.Entity<Ocpp16Transaction>().HasOne(t => t.IdToken)
            .WithMany()
            .HasForeignKey(t => t.IdTokenId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Ocpp16TransactionSample>().ToTable("core_ocpp16_transaction_samples");
        modelBuilder.Entity<Ocpp16TransactionSample>().HasIndex(s => new
        {
            s.ChargingStationId,
            s.TransactionId,
            s.ConnectorId,
            s.Timestamp,
            s.Measurand,
            s.Location,
            s.Context,
            s.Phase,
        }).IsUnique().AreNullsDistinct(false);
        modelBuilder.Entity<Ocpp16TransactionSample>().Property(s => s.Measurand).HasConversion<string>();
        modelBuilder.Entity<Ocpp16TransactionSample>().Property(s => s.Location).HasConversion<string>();
        modelBuilder.Entity<Ocpp16TransactionSample>().Property(s => s.Context).HasConversion<string>();
        modelBuilder.Entity<Ocpp16TransactionSample>().Property(s => s.Phase).HasConversion<string>();
        modelBuilder.Entity<Ocpp16TransactionSample>().HasOne(s => s.ChargingStation)
            .WithMany()
            .HasForeignKey(s => s.ChargingStationId);
        modelBuilder.Entity<Ocpp16TransactionSample>().HasOne(s => s.Transaction)
            .WithMany(t => t.Samples)
            .HasForeignKey(s => s.TransactionId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
