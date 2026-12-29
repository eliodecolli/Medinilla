using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConnectorStatusAndStationStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "EvseId",
                table: "core_evse_connector",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "ConnectorStatus",
                table: "core_evse_connector",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "core_evse_connector",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Info",
                table: "core_evse_connector",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VendorErrorCode",
                table: "core_evse_connector",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VendorId",
                table: "core_evse_connector",
                type: "text",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "LatestBootNotificationReason",
                table: "core_charging_station",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "core_charging_station",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Info",
                table: "core_charging_station",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "core_charging_station",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StatusUpdatedAt",
                table: "core_charging_station",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VendorErrorCode",
                table: "core_charging_station",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VendorId",
                table: "core_charging_station",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "core_evse_connector");

            migrationBuilder.DropColumn(
                name: "Info",
                table: "core_evse_connector");

            migrationBuilder.DropColumn(
                name: "VendorErrorCode",
                table: "core_evse_connector");

            migrationBuilder.DropColumn(
                name: "VendorId",
                table: "core_evse_connector");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "core_charging_station");

            migrationBuilder.DropColumn(
                name: "Info",
                table: "core_charging_station");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "core_charging_station");

            migrationBuilder.DropColumn(
                name: "StatusUpdatedAt",
                table: "core_charging_station");

            migrationBuilder.DropColumn(
                name: "VendorErrorCode",
                table: "core_charging_station");

            migrationBuilder.DropColumn(
                name: "VendorId",
                table: "core_charging_station");

            migrationBuilder.AlterColumn<int>(
                name: "EvseId",
                table: "core_evse_connector",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ConnectorStatus",
                table: "core_evse_connector",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "LatestBootNotificationReason",
                table: "core_charging_station",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
