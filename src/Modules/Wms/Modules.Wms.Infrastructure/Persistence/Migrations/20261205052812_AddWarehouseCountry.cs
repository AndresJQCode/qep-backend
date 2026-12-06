using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseCountry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Aditiva (spec 2026-12-05, país de la bodega §4.5): sólo agrega columnas. Las bodegas que ya existen leen 'CO' por el
            // default, sin reescribir filas ni backfill (D-7); un pod viejo que inserte sin nombrar country también queda en 'CO'.
            migrationBuilder.AddColumn<string>(
                name: "city_name",
                schema: "wms",
                table: "warehouses",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "country",
                schema: "wms",
                table: "warehouses",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                defaultValue: "CO");

            migrationBuilder.AddColumn<Guid>(
                name: "region_id",
                schema: "wms",
                table: "warehouses",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "city_name",
                schema: "wms",
                table: "warehouses");

            migrationBuilder.DropColumn(
                name: "country",
                schema: "wms",
                table: "warehouses");

            migrationBuilder.DropColumn(
                name: "region_id",
                schema: "wms",
                table: "warehouses");
        }
    }
}
