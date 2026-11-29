using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Customers.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerRegionName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "region_name",
                schema: "customers",
                table: "customers",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "region_name",
                schema: "customers",
                table: "customer_billing_profiles",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "region_name",
                schema: "customers",
                table: "customer_addresses",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "region_name",
                schema: "customers",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "region_name",
                schema: "customers",
                table: "customer_billing_profiles");

            migrationBuilder.DropColumn(
                name: "region_name",
                schema: "customers",
                table: "customer_addresses");
        }
    }
}
