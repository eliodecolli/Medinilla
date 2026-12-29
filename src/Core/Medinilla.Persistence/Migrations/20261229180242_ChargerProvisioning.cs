using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChargerProvisioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_core_charging_station_ClientIdentifier",
                table: "core_charging_station");

            migrationBuilder.CreateTable(
                name: "core_charger_credential",
                columns: table => new
                {
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Revoked = table.Column<bool>(type: "boolean", nullable: false),
                    Salt = table.Column<byte[]>(type: "bytea", nullable: false),
                    Hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    Iterations = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_charger_credential", x => x.ChargingStationId);
                    table.ForeignKey(
                        name: "FK_core_charger_credential_core_charging_station_ChargingStati~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_core_charging_station_ClientIdentifier",
                table: "core_charging_station",
                column: "ClientIdentifier",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "core_charger_credential");

            migrationBuilder.DropIndex(
                name: "IX_core_charging_station_ClientIdentifier",
                table: "core_charging_station");

            migrationBuilder.CreateIndex(
                name: "IX_core_charging_station_ClientIdentifier",
                table: "core_charging_station",
                column: "ClientIdentifier");
        }
    }
}
