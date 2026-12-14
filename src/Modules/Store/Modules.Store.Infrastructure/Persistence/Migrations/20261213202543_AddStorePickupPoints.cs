using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Store.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStorePickupPoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "delivery_home",
                schema: "store",
                table: "stores",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "delivery_store_pickup",
                schema: "store",
                table: "stores",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "payment_pay_in_store",
                schema: "store",
                table: "stores",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "store_pickup_points",
                schema: "store",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    address = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    city_id = table.Column<Guid>(type: "uuid", nullable: true),
                    city_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    schedule = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_store_pickup_points", x => x.id);
                    table.ForeignKey(
                        name: "FK_store_pickup_points_stores_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "store",
                        principalTable: "stores",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_store_pickup_points_tenant",
                schema: "store",
                table: "store_pickup_points",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "store_pickup_points",
                schema: "store");

            migrationBuilder.DropColumn(
                name: "delivery_home",
                schema: "store",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "delivery_store_pickup",
                schema: "store",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "payment_pay_in_store",
                schema: "store",
                table: "stores");
        }
    }
}
