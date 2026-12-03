using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBankAndPosAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "CashRegisters",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // M3: mevcut kasalar nakit kasadır (CashRegisterKind.Cash = 1). Ödemeler geriye dönük hesaba yazılmaz (ürün kararı).
            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "CashRegisters",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "UX_CashRegisters_TenantId_ClinicId_Kind_Default",
                table: "CashRegisters",
                columns: new[] { "TenantId", "ClinicId", "Kind" },
                unique: true,
                filter: "[IsDefault] = 1");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CashRegisters_Default_Account",
                table: "CashRegisters",
                sql: "[IsDefault] = 0 OR ([Kind] IN (2, 3) AND [IsActive] = 1)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CashRegisters_Main_Cash",
                table: "CashRegisters",
                sql: "[IsMain] = 0 OR [Kind] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_CashRegisters_TenantId_ClinicId_Kind_Default",
                table: "CashRegisters");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CashRegisters_Default_Account",
                table: "CashRegisters");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CashRegisters_Main_Cash",
                table: "CashRegisters");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "CashRegisters");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "CashRegisters");
        }
    }
}
