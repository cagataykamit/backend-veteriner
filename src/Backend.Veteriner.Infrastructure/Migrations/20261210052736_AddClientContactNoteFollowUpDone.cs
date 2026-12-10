using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddClientContactNoteFollowUpDone : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FollowUpDoneAtUtc",
                table: "ClientContactNotes",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FollowUpDoneByUserId",
                table: "ClientContactNotes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClientContactNotes_DueFollowUps",
                table: "ClientContactNotes",
                columns: new[] { "TenantId", "ClinicId", "FollowUpOn" },
                filter: "[DeletedAtUtc] IS NULL AND [FollowUpOn] IS NOT NULL AND [FollowUpDoneAtUtc] IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClientContactNotes_FollowUpDone_Consistent",
                table: "ClientContactNotes",
                sql: "([FollowUpDoneAtUtc] IS NULL AND [FollowUpDoneByUserId] IS NULL) OR ([FollowUpDoneAtUtc] IS NOT NULL AND [FollowUpDoneByUserId] IS NOT NULL AND [FollowUpOn] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ClientContactNotes_DueFollowUps",
                table: "ClientContactNotes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ClientContactNotes_FollowUpDone_Consistent",
                table: "ClientContactNotes");

            migrationBuilder.DropColumn(
                name: "FollowUpDoneAtUtc",
                table: "ClientContactNotes");

            migrationBuilder.DropColumn(
                name: "FollowUpDoneByUserId",
                table: "ClientContactNotes");
        }
    }
}
