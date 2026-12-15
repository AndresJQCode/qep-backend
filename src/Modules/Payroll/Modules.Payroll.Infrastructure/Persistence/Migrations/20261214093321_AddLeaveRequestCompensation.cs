using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLeaveRequestCompensation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_attachment_type",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_days",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.AddColumn<decimal>(
                name: "compensated_days",
                schema: "payroll",
                table: "leave_requests",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_attachment_type",
                schema: "payroll",
                table: "leave_requests",
                sql: "attachment_file_id IS NULL OR type NOT IN ('Vacation','CompensatedVacation')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_compensated",
                schema: "payroll",
                table: "leave_requests",
                sql: "(type = 'CompensatedVacation' AND compensated_days IS NOT NULL AND days = 0 AND start_date = end_date) OR (type <> 'CompensatedVacation' AND compensated_days IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_days",
                schema: "payroll",
                table: "leave_requests",
                sql: "days >= 1 OR type = 'CompensatedVacation'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests",
                sql: "type IN ('Vacation','GeneralIllness','WorkAccident','Maternity','Paternity','PaidLeave','UnpaidLeave','CompensatedVacation')");

            // Spec 2026-12-14 (compensated vacation): a pending compensation takes no days, so it must not clash with a pending
            // vacation or another compensation of the same day. Narrows the exclusion; no row changes. Added by hand: EF does
            // not model EXCLUDE.
            migrationBuilder.Sql("""
                ALTER TABLE payroll.leave_requests DROP CONSTRAINT "EX_leave_requests_no_overlap";
                ALTER TABLE payroll.leave_requests
                    ADD CONSTRAINT "EX_leave_requests_no_overlap"
                    EXCLUDE USING gist (
                        tenant_id WITH =, company_id WITH =, employee_id WITH =,
                        daterange(start_date, end_date, '[]') WITH &&)
                    WHERE (status = 'Pending' AND type <> 'CompensatedVacation');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only a manual rollback runs this (never a deploy): the compensated rows cannot satisfy the restored type check or
            // the original exclusion, so they go first.
            migrationBuilder.Sql("""
                ALTER TABLE payroll.leave_requests DROP CONSTRAINT "EX_leave_requests_no_overlap";
                DELETE FROM payroll.leave_requests WHERE type = 'CompensatedVacation';
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_attachment_type",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_compensated",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_days",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "compensated_days",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_attachment_type",
                schema: "payroll",
                table: "leave_requests",
                sql: "attachment_file_id IS NULL OR type <> 'Vacation'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_days",
                schema: "payroll",
                table: "leave_requests",
                sql: "days >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests",
                sql: "type IN ('Vacation','GeneralIllness','WorkAccident','Maternity','Paternity','PaidLeave','UnpaidLeave')");

            migrationBuilder.Sql("""
                ALTER TABLE payroll.leave_requests
                    ADD CONSTRAINT "EX_leave_requests_no_overlap"
                    EXCLUDE USING gist (
                        tenant_id WITH =, company_id WITH =, employee_id WITH =,
                        daterange(start_date, end_date, '[]') WITH &&)
                    WHERE (status = 'Pending');
                """);
        }
    }
}
