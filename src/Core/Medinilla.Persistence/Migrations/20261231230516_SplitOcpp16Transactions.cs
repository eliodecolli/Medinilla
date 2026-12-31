using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitOcpp16Transactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "core_ocpp16_transactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StartKey = table.Column<string>(type: "text", nullable: true),
                    StopKey = table.Column<string>(type: "text", nullable: true),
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
                    table.PrimaryKey("PK_core_ocpp16_transactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_ocpp16_transactions_core_charging_station_ChargingStat~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_ocpp16_transactions_core_id_token_IdTokenId",
                        column: x => x.IdTokenId,
                        principalTable: "core_id_token",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "core_ocpp16_transaction_samples",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConnectorId = table.Column<int>(type: "integer", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Measurand = table.Column<string>(type: "text", nullable: false),
                    Location = table.Column<string>(type: "text", nullable: false),
                    Context = table.Column<string>(type: "text", nullable: false),
                    Phase = table.Column<string>(type: "text", nullable: true),
                    Unit = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_ocpp16_transaction_samples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_ocpp16_transaction_samples_core_charging_station_Charg~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_ocpp16_transaction_samples_core_ocpp16_transactions_Tr~",
                        column: x => x.TransactionId,
                        principalTable: "core_ocpp16_transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_transaction_samples_ChargingStationId_Transacti~",
                table: "core_ocpp16_transaction_samples",
                columns: new[] { "ChargingStationId", "TransactionId", "ConnectorId", "Timestamp", "Measurand", "Location", "Context", "Phase" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_transaction_samples_TransactionId",
                table: "core_ocpp16_transaction_samples",
                column: "TransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_transactions_ChargingStationId_StartKey",
                table: "core_ocpp16_transactions",
                columns: new[] { "ChargingStationId", "StartKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_transactions_ChargingStationId_StopKey",
                table: "core_ocpp16_transactions",
                columns: new[] { "ChargingStationId", "StopKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_transactions_IdTokenId",
                table: "core_ocpp16_transactions",
                column: "IdTokenId");

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_transactions_Number",
                table: "core_ocpp16_transactions",
                column: "Number",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "core_ocpp16_transaction_samples");

            migrationBuilder.DropTable(
                name: "core_ocpp16_transactions");
        }
    }
}
