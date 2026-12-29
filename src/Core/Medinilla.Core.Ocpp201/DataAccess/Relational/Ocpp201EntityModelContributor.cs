using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Enums;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.ChargerConfig;
using Microsoft.EntityFrameworkCore;

namespace Medinilla.Core.Ocpp201.DataAccess.Relational;

public sealed class Ocpp201EntityModelContributor : IEntityModelContributor
{
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TransactionEvent>().ToTable("core_transactions_event");
        modelBuilder.Entity<TransactionEvent>().HasIndex(te => new
        {
            te.ChargingStationId,
            te.TransactionId,
            te.SeqNo
        }).IsUnique();
        modelBuilder.Entity<TransactionEvent>().Property(te => te.EventType)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionEvent>().Property(te => te.TriggerReason)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionEvent>().Property(te => te.ChargingState)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionEvent>().Property(te => te.StoppedReason)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionEvent>().HasOne(te => te.ChargingStation)
            .WithMany()
            .HasForeignKey(te => te.ChargingStationId);
        modelBuilder.Entity<TransactionEvent>().HasOne(te => te.IdToken)
            .WithMany()
            .HasForeignKey(te => te.IdTokenId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<TransactionSnapshot>().ToTable("core_transaction_snapshots");
        modelBuilder.Entity<TransactionSnapshot>().HasIndex(ts => new
        {
            ts.ChargingStationId,
            ts.TransactionId
        }).IsUnique();
        modelBuilder.Entity<TransactionSnapshot>().HasOne(ts => ts.ChargingStation)
            .WithMany()
            .HasForeignKey(ts => ts.ChargingStationId);

        modelBuilder.Entity<TransactionSample>().ToTable("core_transaction_samples");
        modelBuilder.Entity<TransactionSample>().HasIndex(ts => new
        {
            ts.ChargingStationId,
            ts.TransactionId
        });
        modelBuilder.Entity<TransactionSample>().Property(ts => ts.Measurand)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionSample>().Property(ts => ts.Location)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionSample>().Property(ts => ts.Context)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionSample>().Property(ts => ts.Phase)
            .HasConversion<string>();
        modelBuilder.Entity<TransactionSample>().HasOne(ts => ts.ChargingStation)
            .WithMany()
            .HasForeignKey(ts => ts.ChargingStationId);
        modelBuilder.Entity<TransactionSample>().HasOne(ts => ts.TransactionEvent)
            .WithMany(te => te.Samples)
            .HasForeignKey(ts => ts.TransactionEventId);

        modelBuilder.Entity<ReportBaseStatus>().ToTable("core_report_base_statuses");
        modelBuilder.Entity<ReportBaseStatus>().HasIndex(r => r.RequestId);
        modelBuilder.Entity<ReportBaseStatus>().HasIndex(r => new { r.RequestId, r.SeqNo })
            .IsUnique();

        modelBuilder.Entity<ChargerComponent>().ToTable("core_charger_components");
        modelBuilder.Entity<ChargerComponent>().HasIndex(cc => cc.ClientIdentifier);
        modelBuilder.Entity<ChargerComponent>().HasIndex(cc => new { cc.ComponentName, cc.ComponentInstance });
        modelBuilder.Entity<ChargerComponent>().HasOne(cc => cc.Connector)
            .WithMany()
            .HasForeignKey(cc => cc.EvseConnectorId);
        modelBuilder.Entity<ChargerComponent>().HasOne(cc => cc.ChargingStation)
            .WithMany()
            .HasForeignKey(cc => cc.ChargingStationId);

        modelBuilder.Entity<ComponentVariable>().ToTable("core_component_variables");
        modelBuilder.Entity<ComponentVariable>().HasIndex(cc => new { cc.Name, cc.AttributeType });
        modelBuilder.Entity<ComponentVariable>().HasIndex(cc => new { cc.Name, cc.Instance });
        modelBuilder.Entity<ComponentVariable>().Property(cv => cv.AttributeType)
            .HasConversion<string>();
        modelBuilder.Entity<ComponentVariable>().Property(cv => cv.Mutability)
            .HasConversion<string>();
        modelBuilder.Entity<ComponentVariable>().HasOne(cv => cv.Component)
            .WithMany(cc => cc.ComponentVariables)
            .HasForeignKey(cv => cv.ChargerComponentId);
    }
}
