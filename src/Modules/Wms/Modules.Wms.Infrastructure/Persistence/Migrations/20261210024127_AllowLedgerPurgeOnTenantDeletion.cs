using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowLedgerPurgeOnTenantDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No borra datos (spec 2026-12-10 §1 y §2.5): sólo reemplaza el cuerpo de wms.reject_ledger_mutation() para que la
            // eliminación de una empresa pueda borrar sus movimientos y los de nadie más. El detalle está en LedgerTenantPurgeSql.
            migrationBuilder.Sql(LedgerTenantPurgeSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Vuelve la función estricta original; el trigger no se toca.
            migrationBuilder.Sql(LedgerTenantPurgeSql.Down);
        }
    }
}
