using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Pos.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddKitchenBoard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ready_items_count",
                schema: "pos",
                table: "table_checks",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ready_at",
                schema: "pos",
                table: "check_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ready_by",
                schema: "pos",
                table: "check_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "served_at",
                schema: "pos",
                table: "check_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "served_by",
                schema: "pos",
                table: "check_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "skips_kitchen",
                schema: "pos",
                table: "check_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "restaurant_settings",
                schema: "pos",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kitchen_excluded_category_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_restaurant_settings", x => x.tenant_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_check_items_cancelled",
                schema: "pos",
                table: "check_items",
                columns: new[] { "tenant_id", "cancelled_at" },
                filter: "status = 'Cancelled'");

            migrationBuilder.CreateIndex(
                name: "IX_check_items_kitchen_pending",
                schema: "pos",
                table: "check_items",
                column: "tenant_id",
                filter: "status = 'Sent' AND NOT skips_kitchen");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "restaurant_settings",
                schema: "pos");

            migrationBuilder.DropIndex(
                name: "IX_check_items_cancelled",
                schema: "pos",
                table: "check_items");

            migrationBuilder.DropIndex(
                name: "IX_check_items_kitchen_pending",
                schema: "pos",
                table: "check_items");

            migrationBuilder.DropColumn(
                name: "ready_items_count",
                schema: "pos",
                table: "table_checks");

            migrationBuilder.DropColumn(
                name: "ready_at",
                schema: "pos",
                table: "check_items");

            migrationBuilder.DropColumn(
                name: "ready_by",
                schema: "pos",
                table: "check_items");

            migrationBuilder.DropColumn(
                name: "served_at",
                schema: "pos",
                table: "check_items");

            migrationBuilder.DropColumn(
                name: "served_by",
                schema: "pos",
                table: "check_items");

            migrationBuilder.DropColumn(
                name: "skips_kitchen",
                schema: "pos",
                table: "check_items");
        }
    }
}
