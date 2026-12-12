using Microsoft.EntityFrameworkCore;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Tarjeta gXTzsqKn, caso 2: la poda de saldos en cero (<c>on_hand = 0 AND reserved = 0</c>), por lotes y con <c>FOR UPDATE SKIP LOCKED</c>
/// como <see cref="BalanceChangeQueue"/>. El <c>DELETE</c> de una sola sentencia sobre todas las empresas tomaba los candados de fila en el
/// orden del heap, distinto del de <c>StockKeyComparer</c> del ledger, y podía cerrar un ciclo con una transacción del ledger. Así
/// nunca espera un candado: una fila que el ledger tiene tomada queda para la próxima pasada, y cada lote retiene a lo sumo
/// <c>batchSize</c> filas durante una sentencia corta.
/// <para>Es mantenimiento global de todas las empresas, como <c>OperationReceipts.PurgeOlderThanAsync</c>: no es un método de repositorio de
/// un caso de uso, así que no recibe <c>tenantId</c>. No escribe saldos en el sentido del ledger: sólo borra los que ya están en cero.</para>
/// </summary>
internal sealed class WmsEmptyBalancePruner(WmsDbContext dbContext)
{
    /// <summary>Borra los saldos en cero de a <paramref name="batchSize"/> hasta que un lote sale incompleto; devuelve cuántos borró.</summary>
    public async Task<int> PruneAsync(int batchSize, CancellationToken cancellationToken)
    {
        var total = 0;
        int deleted;
        do
        {
            // El lote va en un CTE: el planificador no lo reevalúa por cada fila del DELETE (el FOR UPDATE lo materializa, como en
            // BalanceChangeQueue.DequeueAllAsync). La repetición del filtro en el DELETE es defensiva: la fila ya está bloqueada por esta sentencia.
            deleted = await dbContext.Database.ExecuteSqlAsync(
                $"""
                WITH taken AS MATERIALIZED (
                    SELECT id FROM wms.stock_balances
                    WHERE on_hand = 0 AND reserved = 0
                    ORDER BY id
                    LIMIT {batchSize}
                    FOR UPDATE SKIP LOCKED)
                DELETE FROM wms.stock_balances b
                USING taken
                WHERE b.id = taken.id AND b.on_hand = 0 AND b.reserved = 0
                """,
                cancellationToken);
            total += deleted;
        }
        while (deleted == batchSize);

        return total;
    }
}
