using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Pos.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRestaurantFloor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "restaurant_floors",
                schema: "pos",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    width_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    length_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_restaurant_floors", x => x.tenant_id);
                });

            migrationBuilder.CreateTable(
                name: "table_checks",
                schema: "pos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    table_id = table.Column<Guid>(type: "uuid", nullable: false),
                    opened_table_id = table.Column<Guid>(type: "uuid", nullable: false),
                    table_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    guest_count = table.Column<int>(type: "integer", nullable: false),
                    waiter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    waiter_name = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    items_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_table_checks", x => new { x.tenant_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "dining_tables",
                schema: "pos",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    seats = table.Column<int>(type: "integer", nullable: false),
                    shape = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    x = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    z = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    width_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    depth_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    rotation_deg = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dining_tables", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_dining_tables_restaurant_floors_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "pos",
                        principalTable: "restaurant_floors",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "dining_zones",
                schema: "pos",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    x = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    z = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    width_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    depth_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    floor_style = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dining_zones", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_dining_zones_restaurant_floors_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "pos",
                        principalTable: "restaurant_floors",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "floor_elements",
                schema: "pos",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    x = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    z = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    width_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    depth_m = table.Column<decimal>(type: "numeric(9,3)", precision: 9, scale: 3, nullable: false),
                    rotation_deg = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_floor_elements", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "FK_floor_elements_restaurant_floors_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "pos",
                        principalTable: "restaurant_floors",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_table_checks_one_open_per_table",
                schema: "pos",
                table: "table_checks",
                columns: new[] { "tenant_id", "table_id" },
                unique: true,
                filter: "status = 'Open'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dining_tables",
                schema: "pos");

            migrationBuilder.DropTable(
                name: "dining_zones",
                schema: "pos");

            migrationBuilder.DropTable(
                name: "floor_elements",
                schema: "pos");

            migrationBuilder.DropTable(
                name: "table_checks",
                schema: "pos");

            migrationBuilder.DropTable(
                name: "restaurant_floors",
                schema: "pos");
        }
    }
}
