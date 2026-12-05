using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderBrowserIp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "browser_ip",
                schema: "quotations",
                table: "orders",
                type: "character varying(45)",
                maxLength: 45,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_orders_tenant_browser_ip_order_date",
                schema: "quotations",
                table: "orders",
                columns: new[] { "tenant_id", "browser_ip", "order_date" },
                filter: "browser_ip IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_orders_tenant_browser_ip_order_date",
                schema: "quotations",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "browser_ip",
                schema: "quotations",
                table: "orders");
        }
    }
}
