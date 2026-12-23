using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Siigo.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-16: Siigo suelta de su modelo las llamadas fallidas, que pasan a Facturación electrónica. <b>Sin operaciones</b> en
    /// <c>Up</c> ni <c>Down</c>: sólo actualiza el snapshot. EF propondría borrar la tabla: la mueve, sin copiar ni borrar, la migración
    /// <c>MoveCallFailuresFromSiigo</c> de Invoicing, que corre después.
    /// </summary>
    public partial class HandCallFailuresToInvoicing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
