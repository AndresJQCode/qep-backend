using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Payroll.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLeaveRequestReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "annulled_at",
                schema: "payroll",
                table: "leave_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "annulled_by",
                schema: "payroll",
                table: "leave_requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "annulled_by_name",
                schema: "payroll",
                table: "leave_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviewed_at",
                schema: "payroll",
                table: "leave_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reviewed_by",
                schema: "payroll",
                table: "leave_requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reviewed_by_name",
                schema: "payroll",
                table: "leave_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "vacation_id",
                schema: "payroll",
                table: "leave_requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_leave_requests_tenant_status_created",
                schema: "payroll",
                table: "leave_requests",
                columns: new[] { "tenant_id", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_leave_requests_vacation_id",
                schema: "payroll",
                table: "leave_requests",
                column: "vacation_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_annulled",
                schema: "payroll",
                table: "leave_requests",
                sql: "(status = 'Annulled') = (annulled_at IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_rejected_reason",
                schema: "payroll",
                table: "leave_requests",
                sql: "status <> 'Rejected' OR rejection_reason IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_reviewed",
                schema: "payroll",
                table: "leave_requests",
                sql: "(status IN ('Pending','Cancelled')) = (reviewed_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_leave_requests_vacation",
                schema: "payroll",
                table: "leave_requests",
                sql: "vacation_id IS NULL OR status = 'Approved'");

            migrationBuilder.AddForeignKey(
                name: "FK_leave_requests_vacations_vacation_id",
                schema: "payroll",
                table: "leave_requests",
                column: "vacation_id",
                principalSchema: "payroll",
                principalTable: "vacations",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_leave_requests_vacations_vacation_id",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropIndex(
                name: "IX_leave_requests_tenant_status_created",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropIndex(
                name: "IX_leave_requests_vacation_id",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_annulled",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_rejected_reason",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_reviewed",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_leave_requests_vacation",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "annulled_at",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "annulled_by",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "annulled_by_name",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "reviewed_at",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "reviewed_by",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "reviewed_by_name",
                schema: "payroll",
                table: "leave_requests");

            migrationBuilder.DropColumn(
                name: "vacation_id",
                schema: "payroll",
                table: "leave_requests");
        }
    }
}
