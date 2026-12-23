using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectChargeDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "period_from",
                schema: "projects",
                table: "project_charges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "period_to",
                schema: "projects",
                table: "project_charges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "billing_account_currency",
                schema: "projects",
                table: "project_billing_settings",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "billing_account_number",
                schema: "projects",
                table: "project_billing_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "billing_bank_name",
                schema: "projects",
                table: "project_billing_settings",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "billing_company_id",
                schema: "projects",
                table: "project_billing_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "cut_before_change",
                schema: "projects",
                table: "project_billing_settings",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "cut_day",
                schema: "projects",
                table: "project_billing_settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "cut_day_changed_on",
                schema: "projects",
                table: "project_billing_settings",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_charges_open_draft",
                schema: "projects",
                table: "project_charges",
                column: "project_id",
                unique: true,
                filter: "status = 'Draft'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_project_billing_settings_cut_day",
                schema: "projects",
                table: "project_billing_settings",
                sql: "cut_day IS NULL OR cut_day BETWEEN 1 AND 28");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_project_charges_open_draft",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropCheckConstraint(
                name: "CK_project_billing_settings_cut_day",
                schema: "projects",
                table: "project_billing_settings");

            migrationBuilder.DropColumn(
                name: "period_from",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "period_to",
                schema: "projects",
                table: "project_charges");

            migrationBuilder.DropColumn(
                name: "billing_account_currency",
                schema: "projects",
                table: "project_billing_settings");

            migrationBuilder.DropColumn(
                name: "billing_account_number",
                schema: "projects",
                table: "project_billing_settings");

            migrationBuilder.DropColumn(
                name: "billing_bank_name",
                schema: "projects",
                table: "project_billing_settings");

            migrationBuilder.DropColumn(
                name: "billing_company_id",
                schema: "projects",
                table: "project_billing_settings");

            migrationBuilder.DropColumn(
                name: "cut_before_change",
                schema: "projects",
                table: "project_billing_settings");

            migrationBuilder.DropColumn(
                name: "cut_day",
                schema: "projects",
                table: "project_billing_settings");

            migrationBuilder.DropColumn(
                name: "cut_day_changed_on",
                schema: "projects",
                table: "project_billing_settings");
        }
    }
}
