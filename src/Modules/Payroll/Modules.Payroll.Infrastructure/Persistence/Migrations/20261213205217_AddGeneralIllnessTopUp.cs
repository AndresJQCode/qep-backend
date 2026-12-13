using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGeneralIllnessTopUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "general_illness_top_up",
                schema: "payroll",
                table: "company_settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddCheckConstraint(
                name: "CK_company_settings_general_illness_top_up",
                schema: "payroll",
                table: "company_settings",
                sql: "general_illness_top_up IN ('None','FirstTwoDays')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_company_settings_general_illness_top_up",
                schema: "payroll",
                table: "company_settings");

            migrationBuilder.DropColumn(
                name: "general_illness_top_up",
                schema: "payroll",
                table: "company_settings");
        }
    }
}
