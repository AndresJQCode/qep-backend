using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Purchases.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWholesalerFreightAndWithholdings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "freight_subtotal",
                schema: "purchases",
                table: "purchase_orders",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "freight_tax_amount",
                schema: "purchases",
                table: "purchase_orders",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "retention_amount",
                schema: "purchases",
                table: "purchase_orders",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "vat_surplus",
                schema: "purchases",
                table: "purchase_orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "purchase_order_withholdings",
                schema: "purchases",
                columns: table => new
                {
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    tax_rate_percent = table.Column<decimal>(type: "numeric(6,3)", precision: 6, scale: 3, nullable: false),
                    @base = table.Column<decimal>(name: "base", type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_purchase_order_withholdings", x => new { x.order_id, x.sequence });
                    table.ForeignKey(
                        name: "FK_purchase_order_withholdings_purchase_orders_order_id",
                        column: x => x.order_id,
                        principalSchema: "purchases",
                        principalTable: "purchase_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "purchase_order_withholdings",
                schema: "purchases");

            migrationBuilder.DropColumn(
                name: "freight_subtotal",
                schema: "purchases",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "freight_tax_amount",
                schema: "purchases",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "retention_amount",
                schema: "purchases",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "vat_surplus",
                schema: "purchases",
                table: "purchase_orders");
        }
    }
}
