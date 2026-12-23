using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Persistence;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;

namespace Bootstrapper;

/// <summary>
/// Wms → Purchases (puerto <see cref="IStartedReceptions"/>, tarjeta 619), sólo lectura del WMS: qué órdenes de compra ya tienen un
/// documento de entrada, abierto o cerrado, aunque nadie haya contado: ahí quedó copiada la variante de cada línea
/// (<c>InboundDocument.RefreshVariants</c> sólo llena las nulas). Compras no referencia al WMS ni el WMS a Compras
/// (<c>WmsLayerTests</c>), así que el composition root lee <c>wms.inbound_documents</c> por nombre de columna sobre la conexión del
/// <see cref="PurchasesDbContext"/>, como <see cref="PurchasesReceiptsReader"/>: renombrar una columna compila y la consulta falla en
/// ejecución (42703, un 500; lo amarra <c>PurchasesStartedReceptionsTests</c> del WMS). Ver <c>.claude/rules/sql-entre-modulos.md</c>.
/// <para><b>El candado va antes de leer.</b> Por cada orden, en orden de id, toma <c>pg_advisory_xact_lock</c> con el espacio de nombres
/// del WMS y la clave de <see cref="InboundSourceLock"/>, la misma que toma <c>OpenInboundDocumentHandler</c> antes de copiar las líneas
/// de la orden. Sin él, el WMS podría copiar la variante vieja justo mientras Compras la cambia. Es de transacción: lo suelta el commit
/// o el rollback de la transacción de Compras que lo pidió, y fuera de una transacción se soltaría al terminar la sentencia, así que
/// ahí lanza.</para>
/// </summary>
internal sealed class PurchasesStartedReceptions(PurchasesDbContext purchases) : IStartedReceptions
{
    public async Task<IReadOnlySet<Guid>> LockAndFindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        if (purchases.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockAndFindAsync requires an open transaction (BeginTransactionAsync).");
        }

        var wanted = orderIds.Distinct().Order().ToArray();
        foreach (var orderId in wanted)
        {
            var key = InboundSourceLock.KeyFor(InboundSourceTypes.PurchaseOrder, orderId);
            await purchases.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock({AdvisoryLockNamespaces.Wms}, hashtext({key}))", cancellationToken);
        }

        if (wanted.Length == 0)
        {
            return new HashSet<Guid>();
        }

        var started = await purchases.Database
            .SqlQuery<Guid>($"""
                SELECT d.source_id AS "Value" FROM wms.inbound_documents d
                WHERE d.tenant_id = {tenantId} AND d.source_type = {InboundSourceTypes.PurchaseOrder} AND d.source_id = ANY({wanted})
                """)
            .ToListAsync(cancellationToken);
        return started.ToHashSet();
    }
}
