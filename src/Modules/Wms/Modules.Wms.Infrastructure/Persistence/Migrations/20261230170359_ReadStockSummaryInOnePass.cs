using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReadStockSummaryInOnePass : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Tarjeta 945: v_stock_summary deja de agrupar los saldos de todos los tenants. Sólo reemplaza la vista: mismas siete
            // columnas, orden y tipos, así que los pods viejos la leen igual. No toca filas.
            migrationBuilder.Sql(InventoryLedgerSql.CreateStockSummaryViewInOnePass);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(InventoryLedgerSql.CreateStockSummaryViewWithDemandReservations);
        }
    }
}
