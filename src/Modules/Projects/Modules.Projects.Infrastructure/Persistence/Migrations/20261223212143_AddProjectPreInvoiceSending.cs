using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectPreInvoiceSending : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "send_id",
                schema: "projects",
                table: "project_pre_invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sending_since",
                schema: "projects",
                table: "project_pre_invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sent_at",
                schema: "projects",
                table: "project_pre_invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "project_pre_invoice_links",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pre_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_pre_invoice_links", x => x.id);
                    table.ForeignKey(
                        name: "FK_project_pre_invoice_links_project_pre_invoices_pre_invoice_~",
                        column: x => x.pre_invoice_id,
                        principalSchema: "projects",
                        principalTable: "project_pre_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_pre_invoice_links_pre_invoice",
                schema: "projects",
                table: "project_pre_invoice_links",
                column: "pre_invoice_id");

            migrationBuilder.CreateIndex(
                name: "IX_project_pre_invoice_links_token_hash",
                schema: "projects",
                table: "project_pre_invoice_links",
                column: "token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_pre_invoice_links",
                schema: "projects");

            migrationBuilder.DropColumn(
                name: "send_id",
                schema: "projects",
                table: "project_pre_invoices");

            migrationBuilder.DropColumn(
                name: "sending_since",
                schema: "projects",
                table: "project_pre_invoices");

            migrationBuilder.DropColumn(
                name: "sent_at",
                schema: "projects",
                table: "project_pre_invoices");
        }
    }
}
