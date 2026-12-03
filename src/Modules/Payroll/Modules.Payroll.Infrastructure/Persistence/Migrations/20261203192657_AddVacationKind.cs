using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVacationKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "compensated_days",
                schema: "payroll",
                table: "vacations",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "payroll",
                table: "vacations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Enjoyed");

            migrationBuilder.AddCheckConstraint(
                name: "CK_vacations_compensated",
                schema: "payroll",
                table: "vacations",
                sql: "(kind = 'Compensated' AND compensated_days IS NOT NULL AND start_date = end_date AND origin = 'Qep') OR (kind = 'Enjoyed' AND compensated_days IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_vacations_kind",
                schema: "payroll",
                table: "vacations",
                sql: "kind IN ('Enjoyed','Compensated')");

            // Spec 2026-12-03: a compensated vacation takes no days, so the exclusion only looks at the enjoyed ones. Dropping and
            // adding a constraint touches no row, and the new one is more permissive: today's rows (all Enjoyed by the default)
            // cannot violate it.
            migrationBuilder.Sql("""
                ALTER TABLE payroll.vacations DROP CONSTRAINT "EX_vacations_no_overlap";
                ALTER TABLE payroll.vacations
                    ADD CONSTRAINT "EX_vacations_no_overlap"
                    EXCLUDE USING gist (
                        tenant_id WITH =, company_id WITH =, employee_id WITH =,
                        daterange(start_date, end_date, '[]') WITH &&)
                    WHERE (kind = 'Enjoyed');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not to be run with compensated vacations saved (spec «Despliegue»): the exclusion of before would see them as days.
            migrationBuilder.Sql("""
                ALTER TABLE payroll.vacations DROP CONSTRAINT "EX_vacations_no_overlap";
                ALTER TABLE payroll.vacations
                    ADD CONSTRAINT "EX_vacations_no_overlap"
                    EXCLUDE USING gist (
                        tenant_id WITH =, company_id WITH =, employee_id WITH =,
                        daterange(start_date, end_date, '[]') WITH &&);
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_vacations_compensated",
                schema: "payroll",
                table: "vacations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_vacations_kind",
                schema: "payroll",
                table: "vacations");

            migrationBuilder.DropColumn(
                name: "compensated_days",
                schema: "payroll",
                table: "vacations");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "payroll",
                table: "vacations");
        }
    }
}
