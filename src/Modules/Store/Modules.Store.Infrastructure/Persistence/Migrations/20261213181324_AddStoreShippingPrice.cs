using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Store.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStoreShippingPrice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "shipping_price",
                schema: "store",
                table: "store_currencies",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_store_currencies_shipping_price",
                schema: "store",
                table: "store_currencies",
                sql: "shipping_price >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_store_currencies_shipping_price",
                schema: "store",
                table: "store_currencies");

            migrationBuilder.DropColumn(
                name: "shipping_price",
                schema: "store",
                table: "store_currencies");
        }
    }
}
