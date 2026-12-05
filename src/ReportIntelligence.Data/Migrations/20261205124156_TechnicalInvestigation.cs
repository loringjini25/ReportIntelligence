using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReportIntelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class TechnicalInvestigation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TechnicalSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProfileId = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Environment = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    BusinessArea = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Developer = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicalSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TechnicalInspectionRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Operation = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicalInspectionRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TechnicalInspectionRuns_TechnicalSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "TechnicalSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TechnicalResources",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProviderKey = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Scope = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Selected = table.Column<bool>(type: "bit", nullable: false),
                    Current = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicalResources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TechnicalResources_TechnicalSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "TechnicalSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TechnicalSourceReports",
                columns: table => new
                {
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicalSourceReports", x => new { x.SourceId, x.ReportId });
                    table.ForeignKey(
                        name: "FK_TechnicalSourceReports_RegisteredReports_ReportId",
                        column: x => x.ReportId,
                        principalTable: "RegisteredReports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TechnicalSourceReports_TechnicalSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "TechnicalSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TechnicalSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResourceId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Revision = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Hash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Inspected = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Modified = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Definition = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Properties = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    References = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Limitations = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicalSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TechnicalSnapshots_TechnicalResources_ResourceId",
                        column: x => x.ResourceId,
                        principalTable: "TechnicalResources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RequestTechnicalEvidence",
                columns: table => new
                {
                    RequestId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestTechnicalEvidence", x => new { x.RequestId, x.SnapshotId });
                    table.ForeignKey(
                        name: "FK_RequestTechnicalEvidence_Investigations_RequestId",
                        column: x => x.RequestId,
                        principalTable: "Investigations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RequestTechnicalEvidence_TechnicalSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "TechnicalSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RequestTechnicalEvidence_SnapshotId",
                table: "RequestTechnicalEvidence",
                column: "SnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_TechnicalInspectionRuns_SourceId_At",
                table: "TechnicalInspectionRuns",
                columns: new[] { "SourceId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_TechnicalResources_SourceId_ProviderKey",
                table: "TechnicalResources",
                columns: new[] { "SourceId", "ProviderKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TechnicalSnapshots_ResourceId_Inspected",
                table: "TechnicalSnapshots",
                columns: new[] { "ResourceId", "Inspected" });

            migrationBuilder.CreateIndex(
                name: "IX_TechnicalSourceReports_ReportId",
                table: "TechnicalSourceReports",
                column: "ReportId");

            migrationBuilder.CreateIndex(
                name: "IX_TechnicalSources_TenantId_ProfileId_Environment",
                table: "TechnicalSources",
                columns: new[] { "TenantId", "ProfileId", "Environment" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RequestTechnicalEvidence");

            migrationBuilder.DropTable(
                name: "TechnicalInspectionRuns");

            migrationBuilder.DropTable(
                name: "TechnicalSourceReports");

            migrationBuilder.DropTable(
                name: "TechnicalSnapshots");

            migrationBuilder.DropTable(
                name: "TechnicalResources");

            migrationBuilder.DropTable(
                name: "TechnicalSources");
        }
    }
}
