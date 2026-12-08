using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Domain;
using Modules.Wholesale.Application;
using Modules.Wholesale.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Quotations → Wholesale (puerto <see cref="IWholesaleDistributorOrders"/>), sólo lectura. Mayorista no referencia Quotations, así
/// que el composition root lee <c>quotations.orders (tenant_id, source, buyer_tenant_id)</c> por nombre de columna sobre la conexión
/// del <see cref="WholesaleDbContext"/>, para que corra en la transacción del borrado y después de su candado. Renombrarlas compila y
/// rompe la eliminación y el detalle del distribuidor (lo amarra <c>DeleteAcceptedDistributorApiTests</c>). Cuentan todos los
/// estados, anulados incluidos.
/// </summary>
internal sealed class WholesaleDistributorOrders(WholesaleDbContext wholesale) : IWholesaleDistributorOrders
{
    public async Task<bool> AnyAsync(Guid wholesalerTenantId, Guid distributorTenantId, CancellationToken cancellationToken)
    {
        var source = nameof(OrderSource.Wholesale);
        var rows = await wholesale.Database
            .SqlQuery<bool>(
                $"""
                SELECT EXISTS (SELECT 1 FROM quotations.orders
                    WHERE tenant_id = {wholesalerTenantId} AND source = {source} AND buyer_tenant_id = {distributorTenantId}) AS "Value"
                """)
            .ToListAsync(cancellationToken);
        return rows.Single();
    }
}
