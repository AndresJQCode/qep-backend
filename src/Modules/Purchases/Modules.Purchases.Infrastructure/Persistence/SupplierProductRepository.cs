using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Persistence;

internal sealed class SupplierProductRepository(PurchasesDbContext dbContext) : ISupplierProductRepository
{
    public async Task<IReadOnlyList<SupplierProduct>> FindManyAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken)
    {
        var ids = supplierVariantIds.ToArray();
        return await dbContext.SupplierProducts
            .AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.SupplierId == supplierId && ids.Contains(link.SupplierVariantId))
            .ToListAsync(cancellationToken);
    }

    // FOR UPDATE, ordenado por id: dos transacciones que piden los mismos vínculos los toman en el mismo orden y no se
    // abrazan. Sin fila no hay qué bloquear: el alta concurrente la frena el índice único (PurchasesUnitOfWork).
    public async Task<IReadOnlyList<SupplierProduct>> FindManyForUpdateAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken)
    {
        var ids = supplierVariantIds.ToArray();
        return await dbContext.SupplierProducts
            .FromSql(
                $"""
                 SELECT * FROM purchases.supplier_products
                 WHERE tenant_id = {tenantId} AND supplier_id = {supplierId} AND supplier_variant_id = ANY({ids})
                 ORDER BY id
                 FOR UPDATE
                 """)
            .AsTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SupplierProduct>> ListByVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var ids = variantIds.Select(id => (Guid?)id).ToArray();
        return await dbContext.SupplierProducts
            .AsNoTracking()
            .Where(link => link.TenantId == tenantId && ids.Contains(link.VariantId))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlySet<string>> FindPendingCodesAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        var wanted = codes.ToArray();
        var found = await dbContext.SupplierProducts
            .AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.VariantId == null && wanted.Contains(link.NewProductCode!))
            .Select(link => link.NewProductCode!)
            .ToListAsync(cancellationToken);
        return found.ToHashSet(StringComparer.Ordinal);
    }

    public void Add(SupplierProduct link) => dbContext.SupplierProducts.Add(link);
}
