using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFounderClinicOffer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ComplimentaryUntilUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LockedMonthlyPrices",
                table: "TenantSubscriptions",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PriceLockUntilUtc",
                table: "TenantSubscriptions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FreeMonths",
                table: "DiscountRedemptions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PriceLockMonths",
                table: "DiscountRedemptions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "FreeMonths",
                table: "DiscountCodes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PriceLockMonths",
                table: "DiscountCodes",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ComplimentaryUntilUtc",
                table: "TenantSubscriptions");

            migrationBuilder.DropColumn(
                name: "LockedMonthlyPrices",
                table: "TenantSubscriptions");

            migrationBuilder.DropColumn(
                name: "PriceLockUntilUtc",
                table: "TenantSubscriptions");

            migrationBuilder.DropColumn(
                name: "FreeMonths",
                table: "DiscountRedemptions");

            migrationBuilder.DropColumn(
                name: "PriceLockMonths",
                table: "DiscountRedemptions");

            migrationBuilder.DropColumn(
                name: "FreeMonths",
                table: "DiscountCodes");

            migrationBuilder.DropColumn(
                name: "PriceLockMonths",
                table: "DiscountCodes");
        }
    }
}
