using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVacationBalances : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "vacation_balances",
                schema: "payroll",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    initial_days = table.Column<decimal>(type: "numeric(5,2)", nullable: false),
                    as_of_date = table.Column<DateOnly>(type: "date", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vacation_balances", x => x.id);
                    table.CheckConstraint("CK_vacation_balances_initial_days", "initial_days >= 0 AND initial_days <= 360");
                });

            migrationBuilder.CreateIndex(
                name: "IX_vacation_balances_tenant_company_employee",
                schema: "payroll",
                table: "vacation_balances",
                columns: new[] { "tenant_id", "company_id", "employee_id" },
                unique: true);

            // FK real a la compañía (R-19): una compañía con saldos no se borra; CompaniesUnitOfWork traduce el RESTRICT a 422
            // companies.company.in_use. A mano porque EF no modela relaciones entre DbContext de módulos distintos.
            migrationBuilder.AddForeignKey(
                name: "FK_vacation_balances_companies_company_id",
                schema: "payroll",
                table: "vacation_balances",
                column: "company_id",
                principalSchema: "companies",
                principalTable: "companies",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vacation_balances",
                schema: "payroll");
        }
    }
}
