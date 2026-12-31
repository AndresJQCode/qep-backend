using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Hr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmployeeResume : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_employee_activity_action",
                schema: "hr",
                table: "employee_activity");

            migrationBuilder.AddColumn<Guid>(
                name: "resume_file_id",
                schema: "hr",
                table: "employees",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "resume_file_name",
                schema: "hr",
                table: "employees",
                type: "character varying(260)",
                maxLength: 260,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_employees_resume_file_id",
                schema: "hr",
                table: "employees",
                column: "resume_file_id",
                unique: true,
                filter: "resume_file_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_employee_activity_action",
                schema: "hr",
                table: "employee_activity",
                sql: "action IN ('EmployeeCreated','EmployeeImported','PersonalDataUpdated','PaymentUpdated','SalaryCreated','SalaryRewritten','AssignmentCreated','ContractRenewed','ContractConvertedToIndefinite','ContractTypeChanged','ContractTerminated','EmployeeDeactivated','EmployeeReincorporated','DocumentAttached','MedicalExamRecorded','MedicalExamUpdated','MedicalExamDeleted','ExitExamNotAttended','AssignmentRewritten','AssignmentDeleted','ResumeUpdated')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_employees_resume_file_id",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropCheckConstraint(
                name: "CK_employee_activity_action",
                schema: "hr",
                table: "employee_activity");

            migrationBuilder.DropColumn(
                name: "resume_file_id",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "resume_file_name",
                schema: "hr",
                table: "employees");

            migrationBuilder.AddCheckConstraint(
                name: "CK_employee_activity_action",
                schema: "hr",
                table: "employee_activity",
                sql: "action IN ('EmployeeCreated','EmployeeImported','PersonalDataUpdated','PaymentUpdated','SalaryCreated','SalaryRewritten','AssignmentCreated','ContractRenewed','ContractConvertedToIndefinite','ContractTypeChanged','ContractTerminated','EmployeeDeactivated','EmployeeReincorporated','DocumentAttached','MedicalExamRecorded','MedicalExamUpdated','MedicalExamDeleted','ExitExamNotAttended','AssignmentRewritten','AssignmentDeleted')");
        }
    }
}
