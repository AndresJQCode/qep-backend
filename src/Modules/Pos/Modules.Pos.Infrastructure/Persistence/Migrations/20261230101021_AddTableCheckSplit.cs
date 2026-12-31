using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Pos.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTableCheckSplit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "paid_total",
                schema: "pos",
                table: "table_checks",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "check_item_id",
                schema: "pos",
                table: "sale_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "paid_amount",
                schema: "pos",
                table: "check_items",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "paid_quantity",
                schema: "pos",
                table: "check_items",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "paid_total",
                schema: "pos",
                table: "table_checks");

            migrationBuilder.DropColumn(
                name: "check_item_id",
                schema: "pos",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "paid_amount",
                schema: "pos",
                table: "check_items");

            migrationBuilder.DropColumn(
                name: "paid_quantity",
                schema: "pos",
                table: "check_items");
        }
    }
}
