using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReportIntelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTeamsRequestManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TeamsConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(170)", maxLength: 170, nullable: false),
                    Connected = table.Column<bool>(type: "bit", nullable: false),
                    ProtectedCredential = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TeamsConversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceKey = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ExternalId = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: false),
                    TeamId = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: true),
                    Name = table.Column<string>(type: "nvarchar(170)", maxLength: 170, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    Scheduled = table.Column<bool>(type: "bit", nullable: false),
                    HistoryDays = table.Column<int>(type: "int", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "int", nullable: false),
                    NextDue = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LeaseRunId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsConversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TeamsConversations_TeamsConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "TeamsConnections",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ConversationResourceGrants",
                columns: table => new
                {
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ObjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConversationResourceGrants", x => new { x.ConversationId, x.TenantId, x.ObjectId });
                    table.ForeignKey(
                        name: "FK_ConversationResourceGrants_TeamsConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "TeamsConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SynchronizationCheckpoints",
                columns: table => new
                {
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Watermark = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastSuccess = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SynchronizationCheckpoints", x => x.ConversationId);
                    table.ForeignKey(
                        name: "FK_SynchronizationCheckpoints_TeamsConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "TeamsConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SynchronizationRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Started = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Completed = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    State = table.Column<string>(type: "nvarchar(25)", maxLength: 25, nullable: false),
                    Messages = table.Column<int>(type: "int", nullable: false),
                    Requests = table.Column<int>(type: "int", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SynchronizationRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SynchronizationRuns_TeamsConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "TeamsConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TeamsMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceKey = table.Column<string>(type: "nvarchar(481)", maxLength: 481, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ExternalId = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: false),
                    ParentId = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Author = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Text = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: false),
                    WebUrl = table.Column<string>(type: "nvarchar(900)", maxLength: 900, nullable: true),
                    Created = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Modified = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Deleted = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TeamsMessages_TeamsConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "TeamsConversations",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "TeamsMessageVersions",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Modified = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Deleted = table.Column<bool>(type: "bit", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: false),
                    Author = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsMessageVersions", x => new { x.MessageId, x.Version });
                    table.ForeignKey(
                        name: "FK_TeamsMessageVersions_TeamsMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "TeamsMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TeamsRequestDetails",
                columns: table => new
                {
                    InvestigationId = table.Column<string>(type: "nvarchar(64)", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OriginMessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reported = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastClarification = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Intake = table.Column<int>(type: "int", nullable: false),
                    CandidateJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MissingInformation = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    InvestigationOutdated = table.Column<bool>(type: "bit", nullable: false),
                    MergedInto = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ExpectedBehavior = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: true),
                    DatesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsRequestDetails", x => x.InvestigationId);
                    table.ForeignKey(
                        name: "FK_TeamsRequestDetails_Investigations_InvestigationId",
                        column: x => x.InvestigationId,
                        principalTable: "Investigations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TeamsRequestDetails_TeamsConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "TeamsConversations",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_TeamsRequestDetails_TeamsMessages_OriginMessageId",
                        column: x => x.OriginMessageId,
                        principalTable: "TeamsMessages",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "TeamsMessageAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    ExternalId = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Hosted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamsMessageAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TeamsMessageAttachments_TeamsMessageVersions_MessageId_Version",
                        columns: x => new { x.MessageId, x.Version },
                        principalTable: "TeamsMessageVersions",
                        principalColumns: new[] { "MessageId", "Version" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChangeRequestMessages",
                columns: table => new
                {
                    InvestigationId = table.Column<string>(type: "nvarchar(64)", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChangeRequestMessages", x => new { x.InvestigationId, x.MessageId });
                    table.ForeignKey(
                        name: "FK_ChangeRequestMessages_TeamsMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "TeamsMessages",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_ChangeRequestMessages_TeamsRequestDetails_InvestigationId",
                        column: x => x.InvestigationId,
                        principalTable: "TeamsRequestDetails",
                        principalColumn: "InvestigationId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RequestClarifications",
                columns: table => new
                {
                    InvestigationId = table.Column<string>(type: "nvarchar(64)", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageVersion = table.Column<int>(type: "int", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: false),
                    Conflict = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestClarifications", x => new { x.InvestigationId, x.MessageId, x.MessageVersion });
                    table.ForeignKey(
                        name: "FK_RequestClarifications_TeamsMessageVersions_MessageId_MessageVersion",
                        columns: x => new { x.MessageId, x.MessageVersion },
                        principalTable: "TeamsMessageVersions",
                        principalColumns: new[] { "MessageId", "Version" });
                    table.ForeignKey(
                        name: "FK_RequestClarifications_TeamsRequestDetails_InvestigationId",
                        column: x => x.InvestigationId,
                        principalTable: "TeamsRequestDetails",
                        principalColumn: "InvestigationId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RequestClassificationResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvestigationId = table.Column<string>(type: "nvarchar(64)", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageVersion = table.Column<int>(type: "int", nullable: false),
                    ClassifiedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Category = table.Column<int>(type: "int", nullable: false),
                    Confidence = table.Column<decimal>(type: "decimal(4,3)", precision: 4, scale: 3, nullable: false),
                    Producer = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    Language = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                    EvidenceJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestClassificationResults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RequestClassificationResults_TeamsMessageVersions_MessageId_MessageVersion",
                        columns: x => new { x.MessageId, x.MessageVersion },
                        principalTable: "TeamsMessageVersions",
                        principalColumns: new[] { "MessageId", "Version" });
                    table.ForeignKey(
                        name: "FK_RequestClassificationResults_TeamsRequestDetails_InvestigationId",
                        column: x => x.InvestigationId,
                        principalTable: "TeamsRequestDetails",
                        principalColumn: "InvestigationId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChangeRequestMessages_MessageId",
                table: "ChangeRequestMessages",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_ConversationResourceGrants_TenantId_ObjectId_ConversationId",
                table: "ConversationResourceGrants",
                columns: new[] { "TenantId", "ObjectId", "ConversationId" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestClarifications_MessageId_MessageVersion",
                table: "RequestClarifications",
                columns: new[] { "MessageId", "MessageVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestClassificationResults_InvestigationId_ClassifiedAt",
                table: "RequestClassificationResults",
                columns: new[] { "InvestigationId", "ClassifiedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestClassificationResults_MessageId_MessageVersion",
                table: "RequestClassificationResults",
                columns: new[] { "MessageId", "MessageVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_SynchronizationRuns_ConversationId_Started",
                table: "SynchronizationRuns",
                columns: new[] { "ConversationId", "Started" });

            migrationBuilder.CreateIndex(
                name: "IX_TeamsConnections_TenantId_OwnerId_Kind",
                table: "TeamsConnections",
                columns: new[] { "TenantId", "OwnerId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TeamsConversations_ConnectionId_SourceKey",
                table: "TeamsConversations",
                columns: new[] { "ConnectionId", "SourceKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TeamsConversations_Enabled_Scheduled_NextDue",
                table: "TeamsConversations",
                columns: new[] { "Enabled", "Scheduled", "NextDue" });

            migrationBuilder.CreateIndex(
                name: "IX_TeamsMessageAttachments_MessageId_Version",
                table: "TeamsMessageAttachments",
                columns: new[] { "MessageId", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_TeamsMessages_ConversationId_Created",
                table: "TeamsMessages",
                columns: new[] { "ConversationId", "Created" });

            migrationBuilder.CreateIndex(
                name: "IX_TeamsMessages_ConversationId_SourceKey",
                table: "TeamsMessages",
                columns: new[] { "ConversationId", "SourceKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TeamsRequestDetails_ConversationId_OriginMessageId",
                table: "TeamsRequestDetails",
                columns: new[] { "ConversationId", "OriginMessageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TeamsRequestDetails_OriginMessageId",
                table: "TeamsRequestDetails",
                column: "OriginMessageId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChangeRequestMessages");

            migrationBuilder.DropTable(
                name: "ConversationResourceGrants");

            migrationBuilder.DropTable(
                name: "RequestClarifications");

            migrationBuilder.DropTable(
                name: "RequestClassificationResults");

            migrationBuilder.DropTable(
                name: "SynchronizationCheckpoints");

            migrationBuilder.DropTable(
                name: "SynchronizationRuns");

            migrationBuilder.DropTable(
                name: "TeamsMessageAttachments");

            migrationBuilder.DropTable(
                name: "TeamsRequestDetails");

            migrationBuilder.DropTable(
                name: "TeamsMessageVersions");

            migrationBuilder.DropTable(
                name: "TeamsMessages");

            migrationBuilder.DropTable(
                name: "TeamsConversations");

            migrationBuilder.DropTable(
                name: "TeamsConnections");
        }
    }
}
