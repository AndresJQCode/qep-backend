using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Wms → Quotations (puerto <see cref="IOrderAvailableQuantityLookup"/>, tarjeta 939), sólo lectura: lo disponible de cada variante
/// para el detalle del pedido. La consulta, sobre la conexión del <see cref="QuotationsDbContext"/>, es la de
/// <see cref="OwnStockReader"/>, compartida con Compras.
/// </summary>
internal sealed class OrderAvailableQuantityLookup(QuotationsDbContext quotations, ITenantModules modules)
    : IOrderAvailableQuantityLookup
{
    public async Task<IReadOnlyDictionary<Guid, decimal>?> FindAvailableAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var rows = await OwnStockReader.ReadAsync(quotations, modules, tenantId, variantIds, cancellationToken);
        return rows?.ToDictionary(row => row.VariantId, row => row.Available);
    }
}
