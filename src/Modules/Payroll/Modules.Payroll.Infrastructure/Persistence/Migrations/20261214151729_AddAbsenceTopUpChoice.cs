using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAbsenceTopUpChoice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "top_up_choice",
                schema: "payroll",
                table: "absences",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "CompanyPolicy");

            migrationBuilder.AddColumn<string>(
                name: "top_up_reason",
                schema: "payroll",
                table: "absences",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_absences_top_up_choice",
                schema: "payroll",
                table: "absences",
                sql: "top_up_choice IN ('CompanyPolicy','FirstTwoDays','None')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_absences_top_up_choice",
                schema: "payroll",
                table: "absences");

            migrationBuilder.DropColumn(
                name: "top_up_choice",
                schema: "payroll",
                table: "absences");

            migrationBuilder.DropColumn(
                name: "top_up_reason",
                schema: "payroll",
                table: "absences");
        }
    }
}
