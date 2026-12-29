using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KernelTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_core_transaction_samples_core_transactions_event_Transactio~",
                table: "core_transaction_samples");

            migrationBuilder.DropTable(
                name: "core_transaction_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_core_transaction_samples_ChargingStationId_TransactionId",
                table: "core_transaction_samples");

            migrationBuilder.DropIndex(
                name: "IX_core_transaction_samples_TransactionEventId",
                table: "core_transaction_samples");

            migrationBuilder.DropColumn(
                name: "TransactionEventId",
                table: "core_transaction_samples");

            // PostgreSQL has no automatic cast from text to uuid, not even on an empty table.
            migrationBuilder.DropColumn(
                name: "TransactionId",
                table: "core_transaction_samples");

            migrationBuilder.AddColumn<Guid>(
                name: "TransactionId",
                table: "core_transaction_samples",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConnectorId",
                table: "core_transaction_samples",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EvseId",
                table: "core_transaction_samples",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Unit",
                table: "core_transaction_samples",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "core_transactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Protocol = table.Column<string>(type: "text", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WireId = table.Column<string>(type: "text", nullable: true),
                    StartKey = table.Column<string>(type: "text", nullable: true),
                    StopKey = table.Column<string>(type: "text", nullable: true),
                    EvseId = table.Column<int>(type: "integer", nullable: true),
                    ConnectorId = table.Column<int>(type: "integer", nullable: true),
                    PresentedToken = table.Column<string>(type: "text", nullable: true),
                    StopToken = table.Column<string>(type: "text", nullable: true),
                    IdTokenId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuthorizationStatus = table.Column<string>(type: "text", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MeterStartWh = table.Column<decimal>(type: "numeric", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MeterStopWh = table.Column<decimal>(type: "numeric", nullable: true),
                    EnergyWh = table.Column<decimal>(type: "numeric", nullable: true),
                    StopReason = table.Column<string>(type: "text", nullable: true),
                    RawStopReason = table.Column<string>(type: "text", nullable: true),
                    ReviewReason = table.Column<string>(type: "text", nullable: true),
                    IdConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_transactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_transactions_core_charging_station_ChargingStationId",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_transactions_core_id_token_IdTokenId",
                        column: x => x.IdTokenId,
                        principalTable: "core_id_token",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_core_transaction_samples_ChargingStationId_TransactionId_Ev~",
                table: "core_transaction_samples",
                columns: new[] { "ChargingStationId", "TransactionId", "EvseId", "ConnectorId", "Timestamp", "Measurand", "Location", "Context", "Phase" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_core_transaction_samples_TransactionId",
                table: "core_transaction_samples",
                column: "TransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_core_transactions_ChargingStationId_StartKey",
                table: "core_transactions",
                columns: new[] { "ChargingStationId", "StartKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_transactions_ChargingStationId_StopKey",
                table: "core_transactions",
                columns: new[] { "ChargingStationId", "StopKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_transactions_ChargingStationId_WireId",
                table: "core_transactions",
                columns: new[] { "ChargingStationId", "WireId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_transactions_IdTokenId",
                table: "core_transactions",
                column: "IdTokenId");

            migrationBuilder.CreateIndex(
                name: "IX_core_transactions_Number",
                table: "core_transactions",
                column: "Number",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_core_transaction_samples_core_transactions_TransactionId",
                table: "core_transaction_samples",
                column: "TransactionId",
                principalTable: "core_transactions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_core_transaction_samples_core_transactions_TransactionId",
                table: "core_transaction_samples");

            migrationBuilder.DropTable(
                name: "core_transactions");

            migrationBuilder.DropIndex(
                name: "IX_core_transaction_samples_ChargingStationId_TransactionId_Ev~",
                table: "core_transaction_samples");

            migrationBuilder.DropIndex(
                name: "IX_core_transaction_samples_TransactionId",
                table: "core_transaction_samples");

            migrationBuilder.DropColumn(
                name: "ConnectorId",
                table: "core_transaction_samples");

            migrationBuilder.DropColumn(
                name: "EvseId",
                table: "core_transaction_samples");

            migrationBuilder.DropColumn(
                name: "Unit",
                table: "core_transaction_samples");

            migrationBuilder.DropColumn(
                name: "TransactionId",
                table: "core_transaction_samples");

            migrationBuilder.AddColumn<string>(
                name: "TransactionId",
                table: "core_transaction_samples",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "TransactionEventId",
                table: "core_transaction_samples",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "core_transaction_snapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Consumption = table.Column<decimal>(type: "numeric", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TransactionId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_transaction_snapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_transaction_snapshots_core_charging_station_ChargingSt~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_core_transaction_samples_ChargingStationId_TransactionId",
                table: "core_transaction_samples",
                columns: new[] { "ChargingStationId", "TransactionId" });

            migrationBuilder.CreateIndex(
                name: "IX_core_transaction_samples_TransactionEventId",
                table: "core_transaction_samples",
                column: "TransactionEventId");

            migrationBuilder.CreateIndex(
                name: "IX_core_transaction_snapshots_ChargingStationId_TransactionId",
                table: "core_transaction_snapshots",
                columns: new[] { "ChargingStationId", "TransactionId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_core_transaction_samples_core_transactions_event_Transactio~",
                table: "core_transaction_samples",
                column: "TransactionEventId",
                principalTable: "core_transactions_event",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
