using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApprovalLinkFollowUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "awaiting_reply_notified_at",
                schema: "quotations",
                table: "project_approval_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "expiring_notified_at",
                schema: "quotations",
                table: "project_approval_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "first_viewed_at",
                schema: "quotations",
                table: "project_approval_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "follow_up",
                schema: "quotations",
                table: "project_approval_links",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_viewed_at",
                schema: "quotations",
                table: "project_approval_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_approval_links_follow_up",
                schema: "quotations",
                table: "project_approval_links",
                columns: new[] { "tenant_id", "id" },
                filter: "follow_up AND revoked_at IS NULL AND approved_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_project_approval_links_follow_up",
                schema: "quotations",
                table: "project_approval_links");

            migrationBuilder.DropColumn(
                name: "awaiting_reply_notified_at",
                schema: "quotations",
                table: "project_approval_links");

            migrationBuilder.DropColumn(
                name: "expiring_notified_at",
                schema: "quotations",
                table: "project_approval_links");

            migrationBuilder.DropColumn(
                name: "first_viewed_at",
                schema: "quotations",
                table: "project_approval_links");

            migrationBuilder.DropColumn(
                name: "follow_up",
                schema: "quotations",
                table: "project_approval_links");

            migrationBuilder.DropColumn(
                name: "last_viewed_at",
                schema: "quotations",
                table: "project_approval_links");
        }
    }
}
