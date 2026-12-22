using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectChargeInvoiceAndPayment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "invoice_issued_on",
                schema: "projects",
                table: "project_charges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_number",
                schema: "projects",
                table: "project_charges",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "invoice_removed_at",
                schema: "projects",
                table: "project_charges",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_removed_reason",
                schema: "projects",
                table: "project_charges",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_source",
                schema: "projects",
                table: "project_charges",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "paid_on",
                schema: "projects",
                table: "project_charges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payment_note",
                schema: "projects",
                table: "project_charges",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "invoice_issued_on",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "invoice_number",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "invoice_removed_at",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "invoice_removed_reason",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "invoice_source",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "paid_on",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "payment_note",
                schema: "projects",
                table: "project_charges");
        }
    }
}
