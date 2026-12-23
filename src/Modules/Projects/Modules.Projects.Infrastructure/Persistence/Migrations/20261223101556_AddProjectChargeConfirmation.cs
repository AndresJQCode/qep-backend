using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectChargeConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "billing_charges_vat",
                schema: "projects",
                table: "project_charges",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "billing_company_id",
                schema: "projects",
                table: "project_charges",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "billing_company_name",
                schema: "projects",
                table: "project_charges",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "excluded_entry_ids",
                schema: "projects",
                table: "project_charges",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<string>(
                name: "phases",
                schema: "projects",
                table: "project_charges",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "project_charge_lines",
                schema: "projects",
                columns: table => new
                {
                    charge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    time_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    story_id = table.Column<Guid>(type: "uuid", nullable: false),
                    story_number = table.Column<int>(type: "integer", nullable: false),
                    story_title = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    epic_id = table.Column<Guid>(type: "uuid", nullable: true),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    hourly_rate = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    rate_source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    service_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_type_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    tax_percentage = table.Column<int>(type: "integer", nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    late = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_charge_lines", x => new { x.charge_id, x.time_entry_id });
                    table.ForeignKey(
                        name: "FK_project_charge_lines_project_charges_charge_id",
                        column: x => x.charge_id,
                        principalSchema: "projects",
                        principalTable: "project_charges",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_charge_lines",
                schema: "projects");

            migrationBuilder.DropColumn(
                name: "billing_charges_vat",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "billing_company_id",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "billing_company_name",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "excluded_entry_ids",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "phases",
                schema: "projects",
                table: "project_charges");
        }
    }
}
