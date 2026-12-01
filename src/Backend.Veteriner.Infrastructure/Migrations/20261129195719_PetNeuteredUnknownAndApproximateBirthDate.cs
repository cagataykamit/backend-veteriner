using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PetNeuteredUnknownAndApproximateBirthDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "IsNeutered",
                table: "Pets",
                type: "bit",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: false);

            // Onay kutusu "Hayır" ile "işaretlenmedi"yi ayırmıyordu ve içe aktarma boş hücreyi false yazıyordu; eski false değerleri
            // bilinmiyor sayılır. Bundan sonra "Hayır" açıkça seçilir.
            migrationBuilder.Sql("UPDATE [Pets] SET [IsNeutered] = NULL WHERE [IsNeutered] = 0;");

            migrationBuilder.AddColumn<bool>(
                name: "BirthDateIsApproximate",
                table: "Pets",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BirthDateIsApproximate",
                table: "Pets");

            migrationBuilder.Sql("UPDATE [Pets] SET [IsNeutered] = 0 WHERE [IsNeutered] IS NULL;");

            migrationBuilder.AlterColumn<bool>(
                name: "IsNeutered",
                table: "Pets",
                type: "bit",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldNullable: true);
        }
    }
}
