using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Catalog.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductTracksInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "tracks_inventory",
                schema: "catalog",
                table: "products",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            // Un servicio nunca maneja inventario (spec 2026-12-15). Sólo escribe la columna creada
            // arriba: no pisa ningún valor guardado antes de este Up.
            migrationBuilder.Sql("UPDATE catalog.products SET tracks_inventory = false WHERE kind = 'Service';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "tracks_inventory",
                schema: "catalog",
                table: "products");
        }
    }
}
