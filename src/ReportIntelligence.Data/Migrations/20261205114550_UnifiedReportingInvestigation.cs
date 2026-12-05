using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReportIntelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class UnifiedReportingInvestigation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SourceOutdated",
                table: "Investigations",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceSnapshotId",
                table: "Investigations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReportInspectionRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Started = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportInspectionRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    RootId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    Environment = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    BusinessArea = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Developer = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    ConversationsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Recursive = table.Column<bool>(type: "bit", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RegisteredReports",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Format = table.Column<int>(type: "int", nullable: false),
                    RelativePath = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    AliasesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: false),
                    SemanticModel = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Workspace = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Server = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    DefinitionImport = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    DesktopConnectionId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    CurrentSnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SourceModified = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegisteredReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegisteredReports_ReportSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "ReportSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportSourceGrants",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ObjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportSourceGrants", x => new { x.SourceId, x.TenantId, x.ObjectId });
                    table.ForeignKey(
                        name: "FK_ReportSourceGrants_ReportSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "ReportSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Version = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Hash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    InspectedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    EvidenceJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportSnapshots_RegisteredReports_ReportId",
                        column: x => x.ReportId,
                        principalTable: "RegisteredReports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RequestComponentAssociations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ReportId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ComponentId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestComponentAssociations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RequestComponentAssociations_ReportSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "ReportSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RegisteredReports_SourceId_RelativePath",
                table: "RegisteredReports",
                columns: new[] { "SourceId", "RelativePath" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportSnapshots_ReportId_InspectedAt",
                table: "ReportSnapshots",
                columns: new[] { "ReportId", "InspectedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestComponentAssociations_SnapshotId",
                table: "RequestComponentAssociations",
                column: "SnapshotId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportInspectionRuns");

            migrationBuilder.DropTable(
                name: "ReportSourceGrants");

            migrationBuilder.DropTable(
                name: "RequestComponentAssociations");

            migrationBuilder.DropTable(
                name: "ReportSnapshots");

            migrationBuilder.DropTable(
                name: "RegisteredReports");

            migrationBuilder.DropTable(
                name: "ReportSources");

            migrationBuilder.DropColumn(
                name: "SourceOutdated",
                table: "Investigations");

            migrationBuilder.DropColumn(
                name: "SourceSnapshotId",
                table: "Investigations");
        }
    }
}
