using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Siigo.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-15 (facturas y tandas): Siigo suelta de su modelo las facturas y las tandas, que pasan a Facturación electrónica. <b>Sin
    /// operaciones</b> en <c>Up</c> ni <c>Down</c>: sólo actualiza el snapshot. EF propondría borrar las tablas, y son el registro de documentos
    /// legales: las mueve, sin copiar ni borrar, la migración <c>MoveInvoicesFromSiigo</c> de Invoicing, que corre después.
    /// </summary>
    public partial class HandInvoicesToInvoicing : Migration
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
