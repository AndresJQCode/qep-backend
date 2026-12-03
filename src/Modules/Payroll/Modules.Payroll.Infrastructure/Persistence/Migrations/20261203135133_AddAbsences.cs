using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAbsences : Migration
    {
        /// <inheritdoc />
        /// <summary>
        /// Additive only: one new table, nothing deleted or overwritten. The EXCLUDE constraint (no two absences of an employee share a
        /// day) and the FK to the company are added by hand, like <c>AddVacations</c> did: EF models neither. <c>btree_gist</c> is created
        /// with <c>IF NOT EXISTS</c> because the extension may not exist yet.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

            migrationBuilder.CreateTable(
                name: "absences",
                schema: "payroll",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    extension_of = table.Column<Guid>(type: "uuid", nullable: true),
                    previous_month_ibc = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_absences", x => x.id);
                    table.CheckConstraint("CK_absences_dates", "end_date >= start_date");
                    table.CheckConstraint("CK_absences_type", "type IN ('GeneralIllness','WorkAccident','Maternity','Paternity','PaidLeave','UnpaidLeave')");
                    table.ForeignKey(
                        name: "FK_absences_absences_extension_of",
                        column: x => x.extension_of,
                        principalSchema: "payroll",
                        principalTable: "absences",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_absences_tenant_company_employee_start",
                schema: "payroll",
                table: "absences",
                columns: new[] { "tenant_id", "company_id", "employee_id", "start_date" });

            migrationBuilder.CreateIndex(
                name: "UX_absences_extension_of",
                schema: "payroll",
                table: "absences",
                column: "extension_of",
                unique: true,
                filter: "extension_of IS NOT NULL");

            // Real FK to the company (R-19): a company with absences is not deleted.
            migrationBuilder.AddForeignKey(
                name: "FK_absences_companies_company_id",
                schema: "payroll",
                table: "absences",
                column: "company_id",
                principalSchema: "companies",
                principalTable: "companies",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                ALTER TABLE payroll.absences
                    ADD CONSTRAINT "EX_absences_no_overlap"
                    EXCLUDE USING gist (
                        tenant_id WITH =, company_id WITH =, employee_id WITH =,
                        daterange(start_date, end_date, '[]') WITH &&);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "absences",
                schema: "payroll");
        }
    }
}
