using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Pos.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRestaurantCharge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "bill_requested_at",
                schema: "pos",
                table: "table_checks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "table_check_id",
                schema: "pos",
                table: "sales",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "tip_amount",
                schema: "pos",
                table: "sales",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "tip_amount",
                schema: "pos",
                table: "sale_payments",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "suggested_tip_percentage",
                schema: "pos",
                table: "restaurant_settings",
                type: "numeric(4,2)",
                precision: 4,
                scale: 2,
                nullable: false,
                defaultValue: 10m);

            migrationBuilder.AddColumn<decimal>(
                name: "card_tip_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "cash_tip_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "transfer_tip_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "voided_after_close_card_tip_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "voided_after_close_cash_tip_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "voided_after_close_transfer_tip_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_sales_tenant_id_table_check_id",
                schema: "pos",
                table: "sales",
                columns: new[] { "tenant_id", "table_check_id" });

            migrationBuilder.AddForeignKey(
                name: "FK_sales_table_checks_tenant_id_table_check_id",
                schema: "pos",
                table: "sales",
                columns: new[] { "tenant_id", "table_check_id" },
                principalSchema: "pos",
                principalTable: "table_checks",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_sales_table_checks_tenant_id_table_check_id",
                schema: "pos",
                table: "sales");

            migrationBuilder.DropIndex(
                name: "IX_sales_tenant_id_table_check_id",
                schema: "pos",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "bill_requested_at",
                schema: "pos",
                table: "table_checks");

            migrationBuilder.DropColumn(
                name: "table_check_id",
                schema: "pos",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "tip_amount",
                schema: "pos",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "tip_amount",
                schema: "pos",
                table: "sale_payments");

            migrationBuilder.DropColumn(
                name: "suggested_tip_percentage",
                schema: "pos",
                table: "restaurant_settings");

            migrationBuilder.DropColumn(
                name: "card_tip_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "cash_tip_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "transfer_tip_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "voided_after_close_card_tip_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "voided_after_close_cash_tip_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "voided_after_close_transfer_tip_total",
                schema: "pos",
                table: "cash_sessions");
        }
    }
}
