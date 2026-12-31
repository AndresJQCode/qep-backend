using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Notifications.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRestaurantPushDeliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_push_deliveries_target",
                schema: "notifications",
                table: "push_deliveries");

            migrationBuilder.AddColumn<Guid>(
                name: "restaurant_check_id",
                schema: "notifications",
                table: "push_deliveries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_push_deliveries_target",
                schema: "notifications",
                table: "push_deliveries",
                sql: "(task_id IS NOT NULL AND warehouse_id IS NOT NULL) OR conversation_id IS NOT NULL OR restaurant_check_id IS NOT NULL");
        }

        /// <inheritdoc />
        /// <remarks>Spec 982: only a manual rollback runs this. The restaurant deliveries have no other target, so they are deleted
        /// before the narrower <c>CHECK</c> comes back.</remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_push_deliveries_target",
                schema: "notifications",
                table: "push_deliveries");

            migrationBuilder.Sql(
                "DELETE FROM notifications.push_deliveries "
                + "WHERE (task_id IS NULL OR warehouse_id IS NULL) AND conversation_id IS NULL;");

            migrationBuilder.DropColumn(
                name: "restaurant_check_id",
                schema: "notifications",
                table: "push_deliveries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_push_deliveries_target",
                schema: "notifications",
                table: "push_deliveries",
                sql: "(task_id IS NOT NULL AND warehouse_id IS NOT NULL) OR conversation_id IS NOT NULL");
        }
    }
}
