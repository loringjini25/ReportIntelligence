using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReportIntelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class TrackTeamsRetryAndDateResolution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ResolvedEffectiveDate",
                table: "TeamsRequestDetails",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RetryNotBefore",
                table: "TeamsConversations",
                type: "datetimeoffset",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ResolvedEffectiveDate",
                table: "TeamsRequestDetails");

            migrationBuilder.DropColumn(
                name: "RetryNotBefore",
                table: "TeamsConversations");
        }
    }
}
