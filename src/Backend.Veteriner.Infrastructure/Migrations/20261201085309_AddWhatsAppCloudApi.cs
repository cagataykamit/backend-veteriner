using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWhatsAppCloudApi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "WhatsAppConsentChangedAtUtc",
                table: "Clients",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WhatsAppConsentChangedByUserId",
                table: "Clients",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WhatsAppConsentSource",
                table: "Clients",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WhatsAppRemindersAllowed",
                table: "Clients",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "WhatsAppConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Method = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    PhoneNumberId = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    BusinessAccountId = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    DisplayPhoneNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    VerifiedName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    QualityRating = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    DailyRecipientLimit = table.Column<int>(type: "int", nullable: true),
                    ProtectedAccessToken = table.Column<string>(type: "varchar(max)", unicode: false, nullable: true),
                    AccessTokenLast4 = table.Column<string>(type: "varchar(4)", unicode: false, maxLength: 4, nullable: true),
                    ProtectedAppSecret = table.Column<string>(type: "varchar(max)", unicode: false, nullable: true),
                    WebhookKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    WebhookVerifyToken = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    WebhookVerifiedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastWebhookAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    InboundMessageCount = table.Column<int>(type: "int", nullable: false),
                    LastInboundAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SendingEnabled = table.Column<bool>(type: "bit", nullable: false),
                    AppointmentTemplateName = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    VaccinationTemplateName = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    TemplateLanguage = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    SendingBlockedReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SendingBlockedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ConnectedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConnectedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastVerifiedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastVerificationOk = table.Column<bool>(type: "bit", nullable: true),
                    LastVerificationMessage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DisconnectedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WhatsAppConnections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WhatsAppConnections_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WhatsAppMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    SourceEntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ClientId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecipientPhone = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TemplateName = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    TemplateLanguage = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    ParametersJson = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    DedupeKey = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ProviderMessageId = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastErrorCode = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    LastErrorMessage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SendingStartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeliveredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReadAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FailedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WhatsAppMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WhatsAppMessages_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppConnections_ClinicId",
                table: "WhatsAppConnections",
                column: "ClinicId");

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppConnections_TenantId_ClinicId",
                table: "WhatsAppConnections",
                columns: new[] { "TenantId", "ClinicId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppConnections_WebhookKey",
                table: "WhatsAppConnections",
                column: "WebhookKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_ClinicId",
                table: "WhatsAppMessages",
                column: "ClinicId");

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_TenantId_ClientId",
                table: "WhatsAppMessages",
                columns: new[] { "TenantId", "ClientId" });

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_TenantId_ClinicId_CreatedAtUtc",
                table: "WhatsAppMessages",
                columns: new[] { "TenantId", "ClinicId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_TenantId_ClinicId_Status_NextAttemptAtUtc",
                table: "WhatsAppMessages",
                columns: new[] { "TenantId", "ClinicId", "Status", "NextAttemptAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_TenantId_DedupeKey",
                table: "WhatsAppMessages",
                columns: new[] { "TenantId", "DedupeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_TenantId_Kind_SourceEntityId",
                table: "WhatsAppMessages",
                columns: new[] { "TenantId", "Kind", "SourceEntityId" });

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppMessages_TenantId_ProviderMessageId",
                table: "WhatsAppMessages",
                columns: new[] { "TenantId", "ProviderMessageId" },
                filter: "[ProviderMessageId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WhatsAppConnections");

            migrationBuilder.DropTable(
                name: "WhatsAppMessages");

            migrationBuilder.DropColumn(
                name: "WhatsAppConsentChangedAtUtc",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "WhatsAppConsentChangedByUserId",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "WhatsAppConsentSource",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "WhatsAppRemindersAllowed",
                table: "Clients");
        }
    }
}
