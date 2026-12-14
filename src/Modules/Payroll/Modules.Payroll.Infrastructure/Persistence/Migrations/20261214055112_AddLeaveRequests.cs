using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLeaveRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "leave_requests",
                schema: "payroll",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    rejection_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    exceeds_balance = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_leave_requests", x => x.id);
                    table.CheckConstraint("CK_leave_requests_dates", "end_date >= start_date");
                    table.CheckConstraint("CK_leave_requests_days", "days >= 1");
                    table.CheckConstraint("CK_leave_requests_rejection_reason", "rejection_reason IS NULL OR status = 'Rejected'");
                    table.CheckConstraint("CK_leave_requests_status", "status IN ('Pending','Approved','Rejected','Cancelled','Annulled')");
                    table.CheckConstraint("CK_leave_requests_type", "type IN ('Vacation')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_leave_requests_tenant_employee_start",
                schema: "payroll",
                table: "leave_requests",
                columns: new[] { "tenant_id", "employee_id", "start_date" });

            // FK real a la compañía (R-19): una compañía con solicitudes no se borra; CompaniesUnitOfWork traduce el RESTRICT a 422
            // companies.company.in_use. A mano porque EF no modela relaciones entre DbContext de módulos distintos.
            migrationBuilder.AddForeignKey(
                name: "FK_leave_requests_companies_company_id",
                schema: "payroll",
                table: "leave_requests",
                column: "company_id",
                principalSchema: "companies",
                principalTable: "companies",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Spec 2026-12-14: two pending requests of an employee in a company cannot share a day. The handler check cannot see a
            // concurrent insert; this does. btree_gist already exists (AddVacations). Added by hand: EF does not model EXCLUDE.
            migrationBuilder.Sql("""
                ALTER TABLE payroll.leave_requests
                    ADD CONSTRAINT "EX_leave_requests_no_overlap"
                    EXCLUDE USING gist (
                        tenant_id WITH =, company_id WITH =, employee_id WITH =,
                        daterange(start_date, end_date, '[]') WITH &&)
                    WHERE (status = 'Pending');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "leave_requests",
                schema: "payroll");
        }
    }
}
