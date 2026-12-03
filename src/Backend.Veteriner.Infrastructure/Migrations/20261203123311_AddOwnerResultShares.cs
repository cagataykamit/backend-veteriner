using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOwnerResultShares : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OwnerResultShares",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    ResultId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsShared = table.Column<bool>(type: "bit", nullable: false),
                    OwnerNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    SharedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SharedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UnsharedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UnsharedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnerResultShares", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OwnerResultShares_TenantId_Kind_ResultId",
                table: "OwnerResultShares",
                columns: new[] { "TenantId", "Kind", "ResultId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OwnerResultShares_TenantId_PetId_IsShared",
                table: "OwnerResultShares",
                columns: new[] { "TenantId", "PetId", "IsShared" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OwnerResultShares");
        }
    }
}
