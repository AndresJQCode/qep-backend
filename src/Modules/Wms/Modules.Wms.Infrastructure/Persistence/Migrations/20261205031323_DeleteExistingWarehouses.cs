using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeleteExistingWarehouses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Borra datos: autorizado por el owner sólo para esta migración (spec 2026-12-04 semilla inicial, §3.d y D-4). Sin cambio
            // de esquema. Vacía las bodegas de todas las empresas y lo que cuelga de ellas; el detalle está en DeleteExistingWarehousesSql.
            migrationBuilder.Sql(DeleteExistingWarehousesSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Vacío a propósito: lo borrado sólo vuelve con el respaldo previo (pg_dump -n wms).
        }
    }
}
