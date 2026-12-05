using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentSignatories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AdministeredByUserId",
                table: "Vaccinations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ChamberRegistrationNumber",
                table: "Users",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DiplomaNumber",
                table: "Users",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProfessionalTitle",
                table: "Users",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PrescribedByUserId",
                table: "Prescriptions",
                type: "uniqueidentifier",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AdministeredByUserId",
                table: "Vaccinations");

            migrationBuilder.DropColumn(
                name: "ChamberRegistrationNumber",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "DiplomaNumber",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ProfessionalTitle",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "PrescribedByUserId",
                table: "Prescriptions");
        }
    }
}
