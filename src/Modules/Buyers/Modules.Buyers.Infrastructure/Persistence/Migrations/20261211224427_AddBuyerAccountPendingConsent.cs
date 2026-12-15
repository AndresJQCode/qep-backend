using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Buyers.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBuyerAccountPendingConsent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "pending_consent_accepted_at",
                schema: "buyers",
                table: "accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pending_consent_store_host",
                schema: "buyers",
                table: "accounts",
                type: "character varying(253)",
                maxLength: 253,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pending_consent_visitor_ip",
                schema: "buyers",
                table: "accounts",
                type: "character varying(45)",
                maxLength: 45,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pending_consent_accepted_at",
                schema: "buyers",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "pending_consent_store_host",
                schema: "buyers",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "pending_consent_visitor_ip",
                schema: "buyers",
                table: "accounts");
        }
    }
}
