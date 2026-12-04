using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Veteriner.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeviceBridges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    KeyPrefix = table.Column<string>(type: "varchar(12)", unicode: false, maxLength: 12, nullable: false),
                    KeySecretHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                    KeyIssuedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RevokedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RevokedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LastSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    BridgeVersion = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    MachineName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    QueueLength = table.Column<int>(type: "int", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    LastErrorAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ListenersJson = table.Column<string>(type: "nvarchar(max)", maxLength: 8000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceBridges", x => x.Id);
                    table.CheckConstraint("CK_DeviceBridges_KeySecretHash_Length", "DATALENGTH([KeySecretHash]) = 32");
                    table.CheckConstraint("CK_DeviceBridges_Revoke_Consistent", "([RevokedAtUtc] IS NULL AND [RevokedByUserId] IS NULL) OR ([RevokedAtUtc] IS NOT NULL AND [RevokedByUserId] IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "DeviceMatchCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "char(6)", unicode: false, fixedLength: true, maxLength: 6, nullable: false),
                    PetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LabResultId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceMatchCodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeviceResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BridgeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    DeviceName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Protocol = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    DedupKey = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RawStorageKey = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: false),
                    RawContentType = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    RawSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    RawSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    IsParsed = table.Column<bool>(type: "bit", nullable: false),
                    CandidateCodes = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    DevicePatientId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    DevicePatientName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TestName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ResultAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ParsedJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    StudyInstanceUid = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    SopInstanceUid = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    DicomModality = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    ImagingModality = table.Column<int>(type: "int", nullable: true),
                    PreviewStorageKey = table.Column<string>(type: "varchar(200)", unicode: false, maxLength: 200, nullable: true),
                    PreviewSizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    PreviewSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    PetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LabResultId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ImagingRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PreviewFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    MatchCode = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: true),
                    MatchedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    MatchedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DismissedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DismissedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DismissNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceResults", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceBridges_KeyPrefix",
                table: "DeviceBridges",
                column: "KeyPrefix",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeviceBridges_TenantId_ClinicId",
                table: "DeviceBridges",
                columns: new[] { "TenantId", "ClinicId" });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceMatchCodes_TenantId_Code",
                table: "DeviceMatchCodes",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeviceMatchCodes_TenantId_LabResultId",
                table: "DeviceMatchCodes",
                columns: new[] { "TenantId", "LabResultId" },
                unique: true,
                filter: "[LabResultId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceMatchCodes_TenantId_PetId_PetCode",
                table: "DeviceMatchCodes",
                columns: new[] { "TenantId", "PetId" },
                unique: true,
                filter: "[LabResultId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceMatchCodes_TenantId_Sequence",
                table: "DeviceMatchCodes",
                columns: new[] { "TenantId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeviceResults_TenantId_ClinicId_Status_ReceivedAtUtc",
                table: "DeviceResults",
                columns: new[] { "TenantId", "ClinicId", "Status", "ReceivedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceResults_TenantId_DedupKey",
                table: "DeviceResults",
                columns: new[] { "TenantId", "DedupKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeviceResults_TenantId_PetId_StudyInstanceUid",
                table: "DeviceResults",
                columns: new[] { "TenantId", "PetId", "StudyInstanceUid" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeviceBridges");

            migrationBuilder.DropTable(
                name: "DeviceMatchCodes");

            migrationBuilder.DropTable(
                name: "DeviceResults");
        }
    }
}
