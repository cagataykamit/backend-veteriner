using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <summary>
    /// Komisyon paket başına (ADR-037 2026-12-01 ikinci eki): koddaki ve kullanımdaki tek oran Temel oranı olur, Profesyonel ve
    /// Kurumsal aynı değerle doldurulur; tahsilata paket ve uygulanan oran eklenir (var olan satırlar checkout oturumunun hedef
    /// paketi ve kullanımın eski oranıyla).
    /// </summary>
    public partial class AddPlanCommissionRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in new[] { "DiscountCodes", "DiscountRedemptions" })
            {
                migrationBuilder.RenameColumn(
                    name: "CommissionPercent",
                    table: table,
                    newName: "BasicCommissionPercent");
            }

            migrationBuilder.AddColumn<decimal>(
                name: "ProCommissionPercent",
                table: "DiscountCodes",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PremiumCommissionPercent",
                table: "DiscountCodes",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ProCommissionPercent",
                table: "DiscountRedemptions",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PremiumCommissionPercent",
                table: "DiscountRedemptions",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "CommissionPercent",
                table: "DiscountRedemptionCollections",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "PlanCode",
                table: "DiscountRedemptionCollections",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql(
                "UPDATE [DiscountCodes] SET [ProCommissionPercent] = [BasicCommissionPercent], [PremiumCommissionPercent] = [BasicCommissionPercent];");
            migrationBuilder.Sql(
                "UPDATE [DiscountRedemptions] SET [ProCommissionPercent] = [BasicCommissionPercent], [PremiumCommissionPercent] = [BasicCommissionPercent];");
            migrationBuilder.Sql(
                """
                UPDATE c SET
                    [PlanCode] = COALESCE(s.[TargetPlanCode], 0),
                    [CommissionPercent] = r.[BasicCommissionPercent]
                FROM [DiscountRedemptionCollections] c
                INNER JOIN [DiscountRedemptions] r ON r.[Id] = c.[DiscountRedemptionId]
                LEFT JOIN [BillingCheckoutSessions] s ON s.[Id] = c.[CheckoutSessionId];
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PlanCode",
                table: "DiscountRedemptionCollections");

            migrationBuilder.DropColumn(
                name: "CommissionPercent",
                table: "DiscountRedemptionCollections");

            foreach (var table in new[] { "DiscountCodes", "DiscountRedemptions" })
            {
                migrationBuilder.DropColumn(
                    name: "ProCommissionPercent",
                    table: table);

                migrationBuilder.DropColumn(
                    name: "PremiumCommissionPercent",
                    table: table);

                migrationBuilder.RenameColumn(
                    name: "BasicCommissionPercent",
                    table: table,
                    newName: "CommissionPercent");
            }
        }
    }
}
