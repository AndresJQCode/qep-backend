using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Support.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "origin_id",
                schema: "support",
                table: "tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin_kind",
                schema: "support",
                table: "tickets",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin_label",
                schema: "support",
                table: "tickets",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            // D-17: la última versión de un evento de su origen anotada para la tarea; nula, aditiva.
            migrationBuilder.AddColumn<long>(
                name: "origin_event_version",
                schema: "support",
                table: "tickets",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                schema: "support",
                columns: table => new
                {
                    consumer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    claimed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 1)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inbox_messages", x => new { x.consumer, x.message_id });
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_tickets_origin",
                schema: "support",
                table: "tickets",
                sql: "(origin_kind IS NULL AND origin_id IS NULL AND origin_label IS NULL) OR (origin_kind IN ('ProjectQuotation') AND origin_id IS NOT NULL AND origin_label IS NOT NULL AND is_internal)");

            // A mano: EF no indexa propiedades de un tipo complejo, así que el modelo no lo declara (SupportDbContext.TicketOriginIndex).
            migrationBuilder.CreateIndex(
                name: "IX_tickets_tenant_origin",
                schema: "support",
                table: "tickets",
                columns: new[] { "tenant_id", "origin_kind", "origin_id" },
                filter: "origin_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_tickets_tenant_origin",
                schema: "support",
                table: "tickets");

            migrationBuilder.DropTable(
                name: "inbox_messages",
                schema: "support");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tickets_origin",
                schema: "support",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "origin_event_version",
                schema: "support",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "origin_id",
                schema: "support",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "origin_kind",
                schema: "support",
                table: "tickets");

            migrationBuilder.DropColumn(
                name: "origin_label",
                schema: "support",
                table: "tickets");
        }
    }
}
