using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Medinilla.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "core_account",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_account", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "core_report_base_statuses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<long>(type: "bigint", nullable: false),
                    SeqNo = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_report_base_statuses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "core_account_settings",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    AllowedMeasurands = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_account_settings", x => x.AccountId);
                    table.ForeignKey(
                        name: "FK_core_account_settings_core_account_AccountId",
                        column: x => x.AccountId,
                        principalTable: "core_account",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_charging_station",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorizationDetailsId = table.Column<Guid>(type: "uuid", nullable: false),
                    RegistrationStatus = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    ClientIdentifier = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    Vendor = table.Column<string>(type: "text", nullable: false),
                    LatestBootNotificationReason = table.Column<string>(type: "text", nullable: false),
                    Location = table.Column<string>(type: "text", nullable: true),
                    Alias = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_charging_station", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_charging_station_core_account_AccountId",
                        column: x => x.AccountId,
                        principalTable: "core_account",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_auth_details",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthBlob = table.Column<JsonDocument>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_auth_details", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_auth_details_core_charging_station_ChargingStationId",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_auth_user",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisplayName = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    ActiveCredit = table.Column<decimal>(type: "numeric", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_auth_user", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_auth_user_core_charging_station_ChargingStationId",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_command_executions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ChargingStationClientIdentifier = table.Column<string>(type: "text", nullable: false),
                    ActionName = table.Column<string>(type: "text", nullable: false),
                    MessageId = table.Column<string>(type: "text", nullable: false),
                    StartTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Completed = table.Column<bool>(type: "boolean", nullable: false),
                    Error = table.Column<bool>(type: "boolean", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_command_executions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_command_executions_core_charging_station_ChargingStati~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "core_evse_connector",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvseId = table.Column<int>(type: "integer", nullable: false),
                    ConnectorId = table.Column<int>(type: "integer", nullable: false),
                    ConnectorStatus = table.Column<string>(type: "text", nullable: false),
                    ConnectorType = table.Column<string>(type: "text", nullable: true),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_evse_connector", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_evse_connector_core_charging_station_ChargingStationId",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_tariff",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnitName = table.Column<string>(type: "text", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_tariff", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_tariff_core_charging_station_ChargingStationId",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_transaction_snapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<string>(type: "text", nullable: false),
                    Consumption = table.Column<decimal>(type: "numeric", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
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

            migrationBuilder.CreateTable(
                name: "core_id_token",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorizationUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Token = table.Column<string>(type: "text", nullable: false),
                    NormalizedToken = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    IdType = table.Column<string>(type: "text", nullable: false),
                    CreatedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiryDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Blocked = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_id_token", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_id_token_core_auth_user_AuthorizationUserId",
                        column: x => x.AuthorizationUserId,
                        principalTable: "core_auth_user",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_id_token_core_charging_station_ChargingStationId",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_charger_components",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    EvseConnectorId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClientIdentifier = table.Column<string>(type: "text", nullable: false),
                    ComponentName = table.Column<string>(type: "text", nullable: false),
                    ComponentInstance = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_charger_components", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_charger_components_core_charging_station_ChargingStati~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_charger_components_core_evse_connector_EvseConnectorId",
                        column: x => x.EvseConnectorId,
                        principalTable: "core_evse_connector",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "core_transactions_event",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<string>(type: "text", nullable: false),
                    EventType = table.Column<string>(type: "text", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TriggerReason = table.Column<string>(type: "text", nullable: false),
                    SeqNo = table.Column<int>(type: "integer", nullable: false),
                    Offline = table.Column<bool>(type: "boolean", nullable: true),
                    NumberOfPhasesUsed = table.Column<int>(type: "integer", nullable: true),
                    CableMaxCurrent = table.Column<int>(type: "integer", nullable: true),
                    ReservationId = table.Column<int>(type: "integer", nullable: true),
                    ChargingState = table.Column<string>(type: "text", nullable: true),
                    TimeSpentCharging = table.Column<int>(type: "integer", nullable: true),
                    StoppedReason = table.Column<string>(type: "text", nullable: true),
                    RemoteStartId = table.Column<int>(type: "integer", nullable: true),
                    EvseId = table.Column<int>(type: "integer", nullable: true),
                    ConnectorId = table.Column<int>(type: "integer", nullable: true),
                    IdTokenId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuthorizationStatus = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_transactions_event", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_transactions_event_core_charging_station_ChargingStati~",
                        column: x => x.ChargingStationId,
                        principalTable: "core_charging_station",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_core_transactions_event_core_id_token_IdTokenId",
                        column: x => x.IdTokenId,
                        principalTable: "core_id_token",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "core_component_variables",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargerComponentId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Instance = table.Column<string>(type: "text", nullable: true),
                    Value = table.Column<string>(type: "text", nullable: true),
                    Constant = table.Column<bool>(type: "boolean", nullable: true),
                    AttributeType = table.Column<string>(type: "text", nullable: false),
                    Mutability = table.Column<string>(type: "text", nullable: false),
                    Unit = table.Column<string>(type: "text", nullable: true),
                    DataType = table.Column<string>(type: "text", nullable: true),
                    MinLimit = table.Column<decimal>(type: "numeric", nullable: true),
                    MaxLimit = table.Column<decimal>(type: "numeric", nullable: true),
                    ValuesList = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_core_component_variables", x => x.Id);
                    table.ForeignKey(
                        name: "FK_core_component_variables_core_charger_components_ChargerCom~",
                        column: x => x.ChargerComponentId,
                        principalTable: "core_charger_components",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "core_transaction_samples",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<string>(type: "text", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Measurand = table.Column<string>(type: "text", nullable: false),
                    Location = table.Column<string>(type: "text", nullable: false),
                    Context = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    Phase = table.Column<string>(type: "text", nullable: true),
                    Value = table.Column<decimal>(type: "numeric", nullable: false),
                    TransactionEventId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargingStationId = table.Column<Guid>(type: "uuid", nullable: false)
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
                        name: "FK_core_transaction_samples_core_transactions_event_Transactio~",
                        column: x => x.TransactionEventId,
                        principalTable: "core_transactions_event",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_core_auth_details_ChargingStationId",
                table: "core_auth_details",
                column: "ChargingStationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_auth_user_ChargingStationId",
                table: "core_auth_user",
                column: "ChargingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_core_charger_components_ChargingStationId",
                table: "core_charger_components",
                column: "ChargingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_core_charger_components_ClientIdentifier",
                table: "core_charger_components",
                column: "ClientIdentifier");

            migrationBuilder.CreateIndex(
                name: "IX_core_charger_components_ComponentName_ComponentInstance",
                table: "core_charger_components",
                columns: new[] { "ComponentName", "ComponentInstance" });

            migrationBuilder.CreateIndex(
                name: "IX_core_charger_components_EvseConnectorId",
                table: "core_charger_components",
                column: "EvseConnectorId");

            migrationBuilder.CreateIndex(
                name: "IX_core_charging_station_AccountId",
                table: "core_charging_station",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_core_charging_station_ClientIdentifier",
                table: "core_charging_station",
                column: "ClientIdentifier");

            migrationBuilder.CreateIndex(
                name: "IX_core_command_executions_ChargingStationId",
                table: "core_command_executions",
                column: "ChargingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_core_command_executions_MessageId",
                table: "core_command_executions",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_core_component_variables_ChargerComponentId",
                table: "core_component_variables",
                column: "ChargerComponentId");

            migrationBuilder.CreateIndex(
                name: "IX_core_component_variables_Name_AttributeType",
                table: "core_component_variables",
                columns: new[] { "Name", "AttributeType" });

            migrationBuilder.CreateIndex(
                name: "IX_core_component_variables_Name_Instance",
                table: "core_component_variables",
                columns: new[] { "Name", "Instance" });

            migrationBuilder.CreateIndex(
                name: "IX_core_evse_connector_ChargingStationId",
                table: "core_evse_connector",
                column: "ChargingStationId");

            migrationBuilder.CreateIndex(
                name: "IX_core_id_token_AuthorizationUserId",
                table: "core_id_token",
                column: "AuthorizationUserId");

            migrationBuilder.CreateIndex(
                name: "IX_core_id_token_ChargingStationId_NormalizedToken",
                table: "core_id_token",
                columns: new[] { "ChargingStationId", "NormalizedToken" });

            migrationBuilder.CreateIndex(
                name: "IX_core_report_base_statuses_RequestId",
                table: "core_report_base_statuses",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_core_report_base_statuses_RequestId_SeqNo",
                table: "core_report_base_statuses",
                columns: new[] { "RequestId", "SeqNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_tariff_ChargingStationId",
                table: "core_tariff",
                column: "ChargingStationId");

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

            migrationBuilder.CreateIndex(
                name: "IX_core_transactions_event_ChargingStationId_TransactionId_Seq~",
                table: "core_transactions_event",
                columns: new[] { "ChargingStationId", "TransactionId", "SeqNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_core_transactions_event_IdTokenId",
                table: "core_transactions_event",
                column: "IdTokenId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "core_account_settings");

            migrationBuilder.DropTable(
                name: "core_auth_details");

            migrationBuilder.DropTable(
                name: "core_command_executions");

            migrationBuilder.DropTable(
                name: "core_component_variables");

            migrationBuilder.DropTable(
                name: "core_report_base_statuses");

            migrationBuilder.DropTable(
                name: "core_tariff");

            migrationBuilder.DropTable(
                name: "core_transaction_samples");

            migrationBuilder.DropTable(
                name: "core_transaction_snapshots");

            migrationBuilder.DropTable(
                name: "core_charger_components");

            migrationBuilder.DropTable(
                name: "core_transactions_event");

            migrationBuilder.DropTable(
                name: "core_evse_connector");

            migrationBuilder.DropTable(
                name: "core_id_token");

            migrationBuilder.DropTable(
                name: "core_auth_user");

            migrationBuilder.DropTable(
                name: "core_charging_station");

            migrationBuilder.DropTable(
                name: "core_account");
        }
    }
}
