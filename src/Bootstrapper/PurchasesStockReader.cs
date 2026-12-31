using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Persistence;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Wms → Purchases (puerto <see cref="IPurchasesStockReader"/>, tarjeta 611), sólo lectura: el existente propio de cada variante
/// para los candidatos de «Vincular». La consulta, sobre la conexión del <see cref="PurchasesDbContext"/>, es la de
/// <see cref="OwnStockReader"/>, compartida con el detalle del pedido.
/// </summary>
internal sealed class PurchasesStockReader(PurchasesDbContext purchases, ITenantModules modules) : IPurchasesStockReader
{
    public async Task<IReadOnlyDictionary<Guid, decimal>?> FindOnHandAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var rows = await OwnStockReader.ReadAsync(purchases, modules, tenantId, variantIds, cancellationToken);
        return rows?.ToDictionary(row => row.VariantId, row => row.OnHand);
    }
}
