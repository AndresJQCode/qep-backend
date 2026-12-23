using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectPreInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "pre_invoice_enabled",
                schema: "projects",
                table: "project_billing_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "project_pre_invoice_number_counters",
                schema: "projects",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    next_value = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_pre_invoice_number_counters", x => x.tenant_id);
                });

            migrationBuilder.CreateTable(
                name: "project_pre_invoices",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    charge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    bank_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    account_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    account_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    responded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    responded_by = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    void_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_pre_invoices", x => x.id);
                    table.ForeignKey(
                        name: "FK_project_pre_invoices_project_charges_charge_id",
                        column: x => x.charge_id,
                        principalSchema: "projects",
                        principalTable: "project_charges",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_project_pre_invoices_charge",
                schema: "projects",
                table: "project_pre_invoices",
                column: "charge_id");

            migrationBuilder.CreateIndex(
                name: "IX_project_pre_invoices_live_charge",
                schema: "projects",
                table: "project_pre_invoices",
                column: "charge_id",
                unique: true,
                filter: "status NOT IN ('ChangesRequested', 'Voided')");

            migrationBuilder.CreateIndex(
                name: "IX_project_pre_invoices_tenant_number",
                schema: "projects",
                table: "project_pre_invoices",
                columns: new[] { "tenant_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_pre_invoice_number_counters",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "project_pre_invoices",
                schema: "projects");

            migrationBuilder.DropColumn(
                name: "pre_invoice_enabled",
                schema: "projects",
                table: "project_billing_settings");
        }
    }
}
