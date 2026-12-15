using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectQuotationPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "project_estimator_id",
                schema: "quotations",
                table: "quotations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_name",
                schema: "quotations",
                table: "quotations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_plan",
                schema: "quotations",
                table: "quotations",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_stage",
                schema: "quotations",
                table: "quotations",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_quotations_project_stage",
                schema: "quotations",
                table: "quotations",
                sql: "project_stage IN ('Estimating','Pricing','Ready')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_quotations_project_stage",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_estimator_id",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_name",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_plan",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_stage",
                schema: "quotations",
                table: "quotations");
        }
    }
}
