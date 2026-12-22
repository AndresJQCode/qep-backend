using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Persistence;

internal sealed class SupplierProductRepository(PurchasesDbContext dbContext) : ISupplierProductRepository
{
    public async Task<IReadOnlyList<SupplierProduct>> FindManyAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken)
    {
        var ids = supplierVariantIds.Select(id => (Guid?)id).ToArray();
        return await dbContext.SupplierProducts
            .AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.SupplierId == supplierId && ids.Contains(link.SupplierVariantId))
            .ToListAsync(cancellationToken);
    }

    // Los alias de las cuatro lecturas FromSql: FromSql lee las columnas del mapeo por defecto de EF, y ahí el costo (tipo complejo)
    // se llama Cost_UnitCost y Cost_Currency, no unit_cost ni currency; sin ellos falla con «required column not present».
    // FOR UPDATE, ordenado por id: dos transacciones que piden los mismos vínculos los toman en el mismo orden y no se
    // abrazan. Sin fila no hay qué bloquear: el alta concurrente la frena el índice único (PurchasesUnitOfWork).
    public async Task<IReadOnlyList<SupplierProduct>> FindManyForUpdateAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> supplierVariantIds, CancellationToken cancellationToken)
    {
        var ids = supplierVariantIds.ToArray();
        return await dbContext.SupplierProducts
            .FromSql(
                $"""
                 SELECT *, unit_cost AS "Cost_UnitCost", currency AS "Cost_Currency" FROM purchases.supplier_products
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

    public Task<SupplierProduct?> FindAsync(Guid tenantId, SupplierProductId id, CancellationToken cancellationToken) =>
        dbContext.SupplierProducts
            .AsNoTracking()
            .FirstOrDefaultAsync(link => link.TenantId == tenantId && link.Id == id, cancellationToken);

    public async Task<SupplierProduct?> FindForUpdateAsync(
        Guid tenantId, SupplierProductId id, CancellationToken cancellationToken)
    {
        var value = id.Value;
        return (await dbContext.SupplierProducts
            .FromSql(
                $"""
                 SELECT *, unit_cost AS "Cost_UnitCost", currency AS "Cost_Currency" FROM purchases.supplier_products
                 WHERE tenant_id = {tenantId} AND id = {value}
                 FOR UPDATE
                 """)
            .AsTracking()
            .ToListAsync(cancellationToken)).SingleOrDefault();
    }

    public async Task<IReadOnlyList<SupplierProduct>> ListByVariantForUpdateAsync(
        Guid tenantId, Guid variantId, CancellationToken cancellationToken) =>
        await dbContext.SupplierProducts
            .FromSql(
                $"""
                 SELECT *, unit_cost AS "Cost_UnitCost", currency AS "Cost_Currency" FROM purchases.supplier_products
                 WHERE tenant_id = {tenantId} AND variant_id = {variantId}
                 ORDER BY id
                 FOR UPDATE
                 """)
            .AsTracking()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SupplierProduct>> FindBySupplierVariantsForUpdateAsync(
        Guid tenantId, Guid supplierId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var ids = variantIds.ToArray();
        return await dbContext.SupplierProducts
            .FromSql(
                $"""
                 SELECT *, unit_cost AS "Cost_UnitCost", currency AS "Cost_Currency" FROM purchases.supplier_products
                 WHERE tenant_id = {tenantId} AND supplier_id = {supplierId} AND variant_id = ANY({ids})
                 ORDER BY id
                 FOR UPDATE
                 """)
            .AsTracking()
            .ToListAsync(cancellationToken);
    }

    // Una variante por sentencia y en orden de id: dos transacciones que piden las mismas variantes las toman igual y no se abrazan.
    public async Task LockVariantsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockVariantsAsync requires an open transaction (BeginTransactionAsync).");
        }

        foreach (var variantId in variantIds.Distinct().Order())
        {
            var key = SupplierProductVariantLock.Key(tenantId, variantId);
            await dbContext.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock({SupplierProductVariantLock.Namespace}, hashtext({key}))", cancellationToken);
        }
    }

    public void Add(SupplierProduct link) => dbContext.SupplierProducts.Add(link);

    public void Remove(SupplierProduct link) => dbContext.SupplierProducts.Remove(link);
}
