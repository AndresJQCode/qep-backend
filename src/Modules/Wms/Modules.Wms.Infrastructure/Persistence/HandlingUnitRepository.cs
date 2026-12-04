using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class HandlingUnitRepository(WmsDbContext dbContext) : IHandlingUnitRepository
{
    public void Add(HandlingUnit unit) => dbContext.Set<HandlingUnit>().Add(unit);

    public async Task<bool> LockAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var found = await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT id AS "Value" FROM wms.handling_units WHERE tenant_id = {tenantId} AND id = {id} FOR UPDATE
            """).ToListAsync(cancellationToken);
        return found.Count > 0;
    }

    public Task<HandlingUnit?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<HandlingUnit>().SingleOrDefaultAsync(unit => unit.TenantId == tenantId && unit.Id == id, cancellationToken);

    public Task<HandlingUnit?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<HandlingUnit>().AsNoTracking().SingleOrDefaultAsync(unit => unit.TenantId == tenantId && unit.Id == id, cancellationToken);

    public Task<HandlingUnit?> FindByCodeAsync(Guid tenantId, string code, CancellationToken cancellationToken) =>
        dbContext.Set<HandlingUnit>().AsNoTracking()
            .SingleOrDefaultAsync(unit => unit.TenantId == tenantId && unit.Code == code, cancellationToken);

    public async Task<IReadOnlyList<HandlingUnit>> ListBySourceAsync(
        Guid tenantId, string sourceType, Guid sourceId, CancellationToken cancellationToken) =>
        await dbContext.Set<HandlingUnit>().AsNoTracking()
            .Where(unit => unit.TenantId == tenantId && unit.SourceType == sourceType && unit.SourceId == sourceId)
            .OrderBy(unit => unit.CreatedAt)
            .ThenBy(unit => unit.Id)
            .ToListAsync(cancellationToken);

    public Task<IReadOnlyDictionary<Guid, int>> CountLiveBySourceAsync(
        Guid tenantId, string sourceType, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken) =>
        CountBySourceAsync(tenantId, sourceType, sourceIds, includeClosed: false, cancellationToken);

    public Task<IReadOnlyDictionary<Guid, int>> CountBySourceAsync(
        Guid tenantId, string sourceType, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken) =>
        CountBySourceAsync(tenantId, sourceType, sourceIds, includeClosed: true, cancellationToken);

    private async Task<IReadOnlyDictionary<Guid, int>> CountBySourceAsync(
        Guid tenantId, string sourceType, IReadOnlyCollection<Guid> sourceIds, bool includeClosed, CancellationToken cancellationToken)
    {
        if (sourceIds.Count == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var ids = sourceIds.Distinct().ToArray();
        var rows = await dbContext.Set<HandlingUnit>().AsNoTracking()
            .Where(unit => unit.TenantId == tenantId
                && unit.SourceType == sourceType
                && unit.SourceId != null
                && ids.Contains(unit.SourceId.Value)
                && (includeClosed || unit.Status != HandlingUnitStatus.Closed))
            .GroupBy(unit => unit.SourceId!.Value)
            .Select(group => new { SourceId = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.SourceId, row => row.Count);
    }

    public async Task<IReadOnlyList<HandlingUnitContent>> ListContentsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken)
    {
        if (handlingUnitIds.Count == 0)
        {
            return [];
        }

        var ids = handlingUnitIds.ToArray();
        return await dbContext.Database.SqlQuery<HandlingUnitContent>(
            $"""
            SELECT handling_unit_id AS "HandlingUnitId", location_id AS "LocationId", variant_id AS "VariantId", lot_id AS "LotId",
                   sum(on_hand) AS "Quantity"
            FROM wms.stock_balances
            WHERE tenant_id = {tenantId} AND handling_unit_id = ANY({ids}) AND on_hand <> 0
            GROUP BY handling_unit_id, location_id, variant_id, lot_id
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<HandlingUnitStatusContent>> ListContentsByStatusAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken)
    {
        if (handlingUnitIds.Count == 0)
        {
            return [];
        }

        var ids = handlingUnitIds.ToArray();
        var rows = await dbContext.Database.SqlQuery<StatusContentRow>(
            $"""
            SELECT handling_unit_id AS "HandlingUnitId", location_id AS "LocationId", variant_id AS "VariantId", lot_id AS "LotId",
                   status AS "Status", sum(on_hand) AS "Quantity"
            FROM wms.stock_balances
            WHERE tenant_id = {tenantId} AND handling_unit_id = ANY({ids}) AND on_hand <> 0
            GROUP BY handling_unit_id, location_id, variant_id, lot_id, status
            """).ToListAsync(cancellationToken);
        return
        [
            .. rows.Select(row => new HandlingUnitStatusContent(
                row.HandlingUnitId, row.LocationId, row.VariantId, row.LotId, Enum.Parse<StockStatus>(row.Status), row.Quantity)),
        ];
    }

    internal sealed record StatusContentRow(Guid HandlingUnitId, Guid LocationId, Guid VariantId, Guid? LotId, string Status, decimal Quantity);
}
