using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderPickupPoint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "pickup_point_address",
                schema: "quotations",
                table: "orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_point_city_name",
                schema: "quotations",
                table: "orders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_point_name",
                schema: "quotations",
                table: "orders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_point_schedule",
                schema: "quotations",
                table: "orders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pickup_point_address",
                schema: "quotations",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "pickup_point_city_name",
                schema: "quotations",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "pickup_point_name",
                schema: "quotations",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "pickup_point_schedule",
                schema: "quotations",
                table: "orders");
        }
    }
}
