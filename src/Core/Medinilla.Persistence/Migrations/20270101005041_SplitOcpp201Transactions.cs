using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitOcpp201Transactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_core_transactions_event_core_charging_station_ChargingStati~",
                table: "core_transactions_event");

            migrationBuilder.DropForeignKey(
                name: "FK_core_transactions_event_core_id_token_IdTokenId",
                table: "core_transactions_event");

            migrationBuilder.DropTable(
                name: "core_transaction_samples");

            migrationBuilder.DropTable(
                name: "core_transactions");

            migrationBuilder.DropPrimaryKey(
                name: "PK_core_transactions_event",
                table: "core_transactions_event");

            migrationBuilder.RenameTable(
                name: "core_transactions_event",
                newName: "core_ocpp201_transaction_events");

            migrationBuilder.RenameIndex(
                name: "IX_core_transactions_event_IdTokenId",
                table: "core_ocpp201_transaction_events",
                newName: "IX_core_ocpp201_transaction_events_IdTokenId");

            migrationBuilder.RenameIndex(
                name: "IX_core_transactions_event_ChargingStationId_TransactionId_Seq~",
                table: "core_ocpp201_transaction_events",
                newName: "IX_core_ocpp201_transaction_events_ChargingStationId_Transacti~");

            migrationBuilder.AddPrimaryKey(
                name: "PK_core_ocpp201_transaction_events",
                table: "core_ocpp201_transaction_events",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "core_ocpp201_transaction_samples",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionEventId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<string>(type: "text", nullable: false),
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
                    table.PrimaryKey("PK_core_ocpp201_transaction_samples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_ocpp201_transaction_samples_core_charging_station_Char~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_ocpp201_transaction_samples_core_ocpp201_transaction_e~",
                        column: x => x.TransactionEventId,
                        principalTable: "core_ocpp201_transaction_events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_ocpp201_transaction_snapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<string>(type: "text", nullable: false),
                    Consumption = table.Column<decimal>(type: "numeric", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_ocpp201_transaction_snapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_ocpp201_transaction_snapshots_core_charging_station_Ch~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("DELETE FROM \"core_ocpp201_transaction_events\";");

            migrationBuilder.AddCheckConstraint(
                name: "CK_core_ocpp201_transaction_events_TransactionId_not_blank",
                table: "core_ocpp201_transaction_events",
                sql: "\"TransactionId\" ~ '\\S'");

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp201_transaction_samples_ChargingStationId_Transact~",
                table: "core_ocpp201_transaction_samples",
                columns: new[] { "ChargingStationId", "TransactionId" });

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp201_transaction_samples_TransactionEventId",
                table: "core_ocpp201_transaction_samples",
                column: "TransactionEventId");

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp201_transaction_snapshots_ChargingStationId_Transa~",
                table: "core_ocpp201_transaction_snapshots",
                columns: new[] { "ChargingStationId", "TransactionId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_core_ocpp201_transaction_events_core_charging_station_Charg~",
                table: "core_ocpp201_transaction_events",
                column: "ChargingStationId",
                principalTable: "core_charging_station",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_core_ocpp201_transaction_events_core_id_token_IdTokenId",
                table: "core_ocpp201_transaction_events",
                column: "IdTokenId",
                principalTable: "core_id_token",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_core_ocpp201_transaction_events_core_charging_station_Charg~",
                table: "core_ocpp201_transaction_events");

            migrationBuilder.DropForeignKey(
                name: "FK_core_ocpp201_transaction_events_core_id_token_IdTokenId",
                table: "core_ocpp201_transaction_events");

            migrationBuilder.DropTable(
                name: "core_ocpp201_transaction_samples");

            migrationBuilder.DropTable(
                name: "core_ocpp201_transaction_snapshots");

            migrationBuilder.DropPrimaryKey(
                name: "PK_core_ocpp201_transaction_events",
                table: "core_ocpp201_transaction_events");

            migrationBuilder.DropCheckConstraint(
                name: "CK_core_ocpp201_transaction_events_TransactionId_not_blank",
                table: "core_ocpp201_transaction_events");

            migrationBuilder.RenameTable(
                name: "core_ocpp201_transaction_events",
                newName: "core_transactions_event");

            migrationBuilder.RenameIndex(
                name: "IX_core_ocpp201_transaction_events_IdTokenId",
                table: "core_transactions_event",
                newName: "IX_core_transactions_event_IdTokenId");

            migrationBuilder.RenameIndex(
                name: "IX_core_ocpp201_transaction_events_ChargingStationId_Transacti~",
                table: "core_transactions_event",
                newName: "IX_core_transactions_event_ChargingStationId_TransactionId_Seq~");

            migrationBuilder.AddPrimaryKey(
                name: "PK_core_transactions_event",
                table: "core_transactions_event",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "core_transactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdTokenId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuthorizationStatus = table.Column<string>(type: "text", nullable: true),
                    ConnectorId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EnergyWh = table.Column<decimal>(type: "numeric", nullable: true),
                    EvseId = table.Column<int>(type: "integer", nullable: true),
                    IdConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    MeterStartWh = table.Column<decimal>(type: "numeric", nullable: true),
                    MeterStopWh = table.Column<decimal>(type: "numeric", nullable: true),
                    Number = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PresentedToken = table.Column<string>(type: "text", nullable: true),
                    Protocol = table.Column<string>(type: "text", nullable: false),
                    RawStopReason = table.Column<string>(type: "text", nullable: true),
                    ReviewReason = table.Column<string>(type: "text", nullable: true),
                    StartKey = table.Column<string>(type: "text", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StopKey = table.Column<string>(type: "text", nullable: true),
                    StopReason = table.Column<string>(type: "text", nullable: true),
                    StopToken = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    WireId = table.Column<string>(type: "text", nullable: true)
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

            migrationBuilder.CreateTable(
                name: "core_transaction_samples",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConnectorId = table.Column<int>(type: "integer", nullable: true),
                    Context = table.Column<string>(type: "text", nullable: false),
                    EvseId = table.Column<int>(type: "integer", nullable: true),
                    Location = table.Column<string>(type: "text", nullable: false),
                    Measurand = table.Column<string>(type: "text", nullable: false),
                    Phase = table.Column<string>(type: "text", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Unit = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_transaction_samples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_transaction_samples_core_charging_station_ChargingStat~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_transaction_samples_core_transactions_TransactionId",
                        column: x => x.TransactionId,
                        principalTable: "core_transactions",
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
                name: "FK_core_transactions_event_core_charging_station_ChargingStati~",
                table: "core_transactions_event",
                column: "ChargingStationId",
                principalTable: "core_charging_station",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_core_transactions_event_core_id_token_IdTokenId",
                table: "core_transactions_event",
                column: "IdTokenId",
                principalTable: "core_id_token",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
