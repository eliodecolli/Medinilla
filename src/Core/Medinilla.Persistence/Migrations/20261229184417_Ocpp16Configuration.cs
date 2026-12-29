using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Ocpp16Configuration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "core_ocpp16_configuration_keys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    NormalizedKey = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: true),
                    ReadOnly = table.Column<bool>(type: "boolean", nullable: false),
                    RebootRequired = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_ocpp16_configuration_keys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_ocpp16_configuration_keys_core_charging_station_Chargi~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_ocpp16_pending_configuration_changes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<string>(type: "text", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_ocpp16_pending_configuration_changes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_ocpp16_pending_configuration_changes_core_charging_sta~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_configuration_keys_ChargingStationId_Normalized~",
                table: "core_ocpp16_configuration_keys",
                columns: new[] { "ChargingStationId", "NormalizedKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_pending_configuration_changes_ChargingStationId",
                table: "core_ocpp16_pending_configuration_changes",
                column: "ChargingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_pending_configuration_changes_CreatedAt",
                table: "core_ocpp16_pending_configuration_changes",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_core_ocpp16_pending_configuration_changes_MessageId",
                table: "core_ocpp16_pending_configuration_changes",
                column: "MessageId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "core_ocpp16_configuration_keys");

            migrationBuilder.DropTable(
                name: "core_ocpp16_pending_configuration_changes");
        }
    }
}
