using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddChargeDueDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "DueDate",
                table: "Charges",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Charges_TenantId_DueDate",
                table: "Charges",
                columns: new[] { "TenantId", "DueDate" },
                filter: "[DueDate] IS NOT NULL AND [VoidedAtUtc] IS NULL")
                .Annotation("SqlServer:Include", new[] { "ClinicId", "ClientId", "Amount", "AllocatedAmount" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Charges_TenantId_DueDate",
                table: "Charges");

            migrationBuilder.DropColumn(
                name: "DueDate",
                table: "Charges");
        }
    }
}
