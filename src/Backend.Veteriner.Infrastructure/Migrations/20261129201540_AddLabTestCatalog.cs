using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLabTestCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "LabTestDefinitionId",
                table: "LabResults",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LabTestDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    ServiceProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CopiedFromId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabTestDefinitions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LabTestDefinitions_Products_ServiceProductId",
                        column: x => x.ServiceProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LabTestParameters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    ReferenceLow = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    ReferenceHigh = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    LabTestDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabTestParameters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LabTestParameters_LabTestDefinitions_LabTestDefinitionId",
                        column: x => x.LabTestDefinitionId,
                        principalTable: "LabTestDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LabTestReferenceRanges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ParameterCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    SpeciesId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Low = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    High = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    LabTestDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabTestReferenceRanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LabTestReferenceRanges_LabTestDefinitions_LabTestDefinitionId",
                        column: x => x.LabTestDefinitionId,
                        principalTable: "LabTestDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LabTestDefinitions_Code",
                table: "LabTestDefinitions",
                column: "Code",
                unique: true,
                filter: "[TenantId] IS NULL AND [Code] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LabTestDefinitions_ServiceProductId",
                table: "LabTestDefinitions",
                column: "ServiceProductId");

            migrationBuilder.CreateIndex(
                name: "IX_LabTestDefinitions_TenantId",
                table: "LabTestDefinitions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_LabTestParameters_LabTestDefinitionId",
                table: "LabTestParameters",
                column: "LabTestDefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_LabTestReferenceRanges_LabTestDefinitionId",
                table: "LabTestReferenceRanges",
                column: "LabTestDefinitionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LabTestParameters");

            migrationBuilder.DropTable(
                name: "LabTestReferenceRanges");

            migrationBuilder.DropTable(
                name: "LabTestDefinitions");

            migrationBuilder.DropColumn(
                name: "LabTestDefinitionId",
                table: "LabResults");
        }
    }
}
