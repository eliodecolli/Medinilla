using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChargerKeyRotation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "KeyVersion",
                table: "core_charger_credential",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("""UPDATE core_charger_credential SET "KeyVersion" = "Version";""");

            migrationBuilder.AddColumn<byte[]>(
                name: "PendingHash",
                table: "core_charger_credential",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PendingIterations",
                table: "core_charger_credential",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PendingKeyVersion",
                table: "core_charger_credential",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingMessageId",
                table: "core_charger_credential",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "PendingSalt",
                table: "core_charger_credential",
                type: "bytea",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "KeyVersion",
                table: "core_charger_credential");

            migrationBuilder.DropColumn(
                name: "PendingHash",
                table: "core_charger_credential");

            migrationBuilder.DropColumn(
                name: "PendingIterations",
                table: "core_charger_credential");

            migrationBuilder.DropColumn(
                name: "PendingKeyVersion",
                table: "core_charger_credential");

            migrationBuilder.DropColumn(
                name: "PendingMessageId",
                table: "core_charger_credential");

            migrationBuilder.DropColumn(
                name: "PendingSalt",
                table: "core_charger_credential");
        }
    }
}
