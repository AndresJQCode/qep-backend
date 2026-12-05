using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Notifications.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddConversationPushDeliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "warehouse_id",
                schema: "notifications",
                table: "push_deliveries",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "task_id",
                schema: "notifications",
                table: "push_deliveries",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "conversation_id",
                schema: "notifications",
                table: "push_deliveries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_push_deliveries_target",
                schema: "notifications",
                table: "push_deliveries",
                sql: "(task_id IS NOT NULL AND warehouse_id IS NOT NULL) OR conversation_id IS NOT NULL");
        }

        /// <inheritdoc />
        /// <remarks>Spec 2026-12-04 §2.6: only a manual rollback runs this. The conversation deliveries have no task to keep, so they are
        /// deleted before the two <c>NOT NULL</c> come back (EF's default would have turned them into rows of task <c>00000000-…</c>).</remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_push_deliveries_target",
                schema: "notifications",
                table: "push_deliveries");

            migrationBuilder.Sql(
                "DELETE FROM notifications.push_deliveries WHERE task_id IS NULL OR warehouse_id IS NULL;");

            migrationBuilder.DropColumn(
                name: "conversation_id",
                schema: "notifications",
                table: "push_deliveries");

            migrationBuilder.AlterColumn<Guid>(
                name: "warehouse_id",
                schema: "notifications",
                table: "push_deliveries",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "task_id",
                schema: "notifications",
                table: "push_deliveries",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
