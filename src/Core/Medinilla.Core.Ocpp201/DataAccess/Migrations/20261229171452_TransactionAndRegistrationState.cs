using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Medinilla.Core.Ocpp201.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class TransactionAndRegistrationState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_core_id_token_ChargingStationId_Token",
                table: "core_id_token");

            migrationBuilder.AddColumn<string>(
                name: "AuthorizationStatus",
                table: "core_transactions_event",
                type: "text",
                nullable: true);

            migrationBuilder.AlterColumn<DateTime>(
                name: "StartedAt",
                table: "core_transaction_snapshots",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<string>(
                name: "NormalizedToken",
                table: "core_id_token",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RegistrationStatus",
                table: "core_charging_station",
                type: "text",
                nullable: false,
                defaultValue: "");

            // A station row only exists after a successful boot. Booted = false only meant disconnected.
            migrationBuilder.Sql("""UPDATE core_charging_station SET "RegistrationStatus" = 'Accepted';""");

            migrationBuilder.DropColumn(
                name: "Booted",
                table: "core_charging_station");

            migrationBuilder.Sql("""UPDATE core_id_token SET "NormalizedToken" = upper(btrim("Token", E' \t\r\n'));""");

            // StartedAt was never assigned, so it holds DateTime.MinValue, which Npgsql stores as -infinity.
            migrationBuilder.Sql("""UPDATE core_transaction_snapshots SET "StartedAt" = NULL WHERE "StartedAt" < '0002-01-01T00:00:00Z';""");

            // The old sample rules were never enforced. They are now, and would refuse every token.
            migrationBuilder.Sql("""UPDATE core_auth_details SET "AuthBlob" = '{}' WHERE "AuthBlob"::jsonb = '{"expiryCheck":{"flag":true},"evseCheck":{"evses":[{"evseId":12345,"allowed":true},{"evseId":67890,"allowed":false},{"evseId":11223,"allowed":true}]},"locationCheck":{"blockedLocations":["LOC-001","LOC-002","LOC-003"]},"creditCheck":null,"dateRangeCheck":{"start":"2024-12-06T00:00:00","end":"2024-12-07T00:00:00"}}'::jsonb;""");

            migrationBuilder.CreateIndex(
                name: "IX_core_id_token_ChargingStationId_NormalizedToken",
                table: "core_id_token",
                columns: new[] { "ChargingStationId", "NormalizedToken" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_core_id_token_ChargingStationId_NormalizedToken",
                table: "core_id_token");

            migrationBuilder.DropColumn(
                name: "AuthorizationStatus",
                table: "core_transactions_event");

            migrationBuilder.DropColumn(
                name: "NormalizedToken",
                table: "core_id_token");

            migrationBuilder.AddColumn<bool>(
                name: "Booted",
                table: "core_charging_station",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""UPDATE core_charging_station SET "Booted" = ("RegistrationStatus" = 'Accepted');""");

            migrationBuilder.DropColumn(
                name: "RegistrationStatus",
                table: "core_charging_station");

            migrationBuilder.AlterColumn<DateTime>(
                name: "StartedAt",
                table: "core_transaction_snapshots",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified),
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_id_token_ChargingStationId_Token",
                table: "core_id_token",
                columns: new[] { "ChargingStationId", "Token" });
        }
    }
}
