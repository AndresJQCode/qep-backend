using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLeaveRequestAttachments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.AddColumn<Guid>(
                name: "absence_id",
                schema: "payroll",
                table: "leave_requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "attachment_file_id",
                schema: "payroll",
                table: "leave_requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "attachment_file_name",
                schema: "payroll",
                table: "leave_requests",
                type: "character varying(260)",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_extension",
                schema: "payroll",
                table: "leave_requests",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_leave_requests_absence_id",
                schema: "payroll",
                table: "leave_requests",
                column: "absence_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_absence",
                schema: "payroll",
                table: "leave_requests",
                sql: "absence_id IS NULL OR status = 'Approved'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_attachment",
                schema: "payroll",
                table: "leave_requests",
                sql: "(attachment_file_id IS NULL) = (attachment_file_name IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_attachment_required",
                schema: "payroll",
                table: "leave_requests",
                sql: "type NOT IN ('GeneralIllness','WorkAccident','Maternity','Paternity') OR attachment_file_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_attachment_type",
                schema: "payroll",
                table: "leave_requests",
                sql: "attachment_file_id IS NULL OR type <> 'Vacation'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_extension",
                schema: "payroll",
                table: "leave_requests",
                sql: "NOT is_extension OR type IN ('GeneralIllness','WorkAccident')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests",
                sql: "type IN ('Vacation','GeneralIllness','WorkAccident','Maternity','Paternity','PaidLeave','UnpaidLeave')");

            migrationBuilder.AddForeignKey(
                name: "FK_leave_requests_absences_absence_id",
                schema: "payroll",
                table: "leave_requests",
                column: "absence_id",
                principalSchema: "payroll",
                principalTable: "absences",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_leave_requests_absences_absence_id",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropIndex(
                name: "IX_leave_requests_absence_id",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_absence",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_attachment",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_attachment_required",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_attachment_type",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_extension",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "absence_id",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "attachment_file_id",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "attachment_file_name",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "is_extension",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_type",
                schema: "payroll",
                table: "leave_requests",
                sql: "type IN ('Vacation')");
        }
    }
}
