using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServiceChargeSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ServiceProductId",
                table: "Treatments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ServiceQuantity",
                table: "Treatments",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ClinicChargeSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefaultExaminationFeeProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClinicChargeSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ClinicChargeSettings_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ClinicChargeSettings_Products_DefaultExaminationFeeProductId",
                        column: x => x.DefaultExaminationFeeProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ClinicReasonExaminationFees",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AppointmentReasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClinicChargeSettingsId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClinicReasonExaminationFees", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ClinicReasonExaminationFees_AppointmentReasons_AppointmentReasonId",
                        column: x => x.AppointmentReasonId,
                        principalTable: "AppointmentReasons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ClinicReasonExaminationFees_ClinicChargeSettings_ClinicChargeSettingsId",
                        column: x => x.ClinicChargeSettingsId,
                        principalTable: "ClinicChargeSettings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ClinicReasonExaminationFees_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClinicChargeSettings_ClinicId",
                table: "ClinicChargeSettings",
                column: "ClinicId");

            migrationBuilder.CreateIndex(
                name: "IX_ClinicChargeSettings_DefaultExaminationFeeProductId",
                table: "ClinicChargeSettings",
                column: "DefaultExaminationFeeProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ClinicChargeSettings_TenantId_ClinicId",
                table: "ClinicChargeSettings",
                columns: new[] { "TenantId", "ClinicId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClinicReasonExaminationFees_AppointmentReasonId",
                table: "ClinicReasonExaminationFees",
                column: "AppointmentReasonId");

            migrationBuilder.CreateIndex(
                name: "IX_ClinicReasonExaminationFees_ClinicChargeSettingsId_AppointmentReasonId",
                table: "ClinicReasonExaminationFees",
                columns: new[] { "ClinicChargeSettingsId", "AppointmentReasonId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClinicReasonExaminationFees_ProductId",
                table: "ClinicReasonExaminationFees",
                column: "ProductId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClinicReasonExaminationFees");

            migrationBuilder.DropTable(
                name: "ClinicChargeSettings");

            migrationBuilder.DropColumn(
                name: "ServiceProductId",
                table: "Treatments");

            migrationBuilder.DropColumn(
                name: "ServiceQuantity",
                table: "Treatments");
        }
    }
}
