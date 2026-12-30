using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;

namespace Modules.Quotations.Infrastructure.Persistence;

internal sealed class DraftCatalogRefreshQueue(QuotationsDbContext dbContext) : IDraftCatalogRefreshQueue
{
    internal const int PerTenant = 10;
    internal const int BatchSize = 50;

    // El WHERE de estados repite Quotation.FollowsLiveData: si cambia uno, cambia el otro. Un solo INSERT ordenado por id, así dos
    // expansiones a la vez toman las filas en el mismo orden y no se cruzan.
    public Task<int> EnqueueAsync(
        Guid tenantId, IReadOnlyList<Guid>? variantIds, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var everyDraft = variantIds is null;
        var ids = variantIds?.ToArray() ?? [];
        return dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO quotations.draft_catalog_refreshes (quotation_id, tenant_id, requested_at, next_attempt_at, attempts)
            SELECT q.id, q.tenant_id, {at}, {at}, 0
            FROM quotations.quotations q
            WHERE q.tenant_id = {tenantId}
              AND q.status = 'Draft' AND q.sent_at IS NULL AND q.deleted_at IS NULL
              AND q.kind = 'Standard' AND q.project_stage IS NULL
              AND ({everyDraft} OR q.id IN (SELECT i.quotation_id FROM quotations.quotation_items i WHERE i.variant_id = ANY({ids})))
            ORDER BY q.id
            ON CONFLICT (quotation_id) DO UPDATE
            SET requested_at = EXCLUDED.requested_at, next_attempt_at = EXCLUDED.next_attempt_at, attempts = 0
            """,
            cancellationToken);
    }

    public async Task<IReadOnlyList<DraftCatalogRefresh>> ListDueAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        var rows = await dbContext.DraftCatalogRefreshes
            .FromSql(DueSql(at))
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => new DraftCatalogRefresh(row.QuotationId, row.TenantId, row.RequestedAt, row.Attempts))];
    }

    // La consulta del lote, aparte para que la prueba mida la misma que corre. Salta de tenant en tenant por
    // IX_draft_catalog_refreshes_tenant_due y toma PerTenant de cada uno, así que no lee toda la cola. El orden por puesto dentro del
    // tenant antes que por antigüedad: así la fila de un tenant con una sola no hace cola detrás de las diez de cada uno de los que
    // tienen miles. Se ejecuta sin componer nada encima: un WITH no admite quedar dentro de otra consulta.
    internal static FormattableString DueSql(DateTimeOffset at) =>
        $"""
        WITH RECURSIVE tenants AS (
            (SELECT r.tenant_id FROM quotations.draft_catalog_refreshes r ORDER BY r.tenant_id LIMIT 1)
            UNION ALL
            SELECT (SELECT r.tenant_id FROM quotations.draft_catalog_refreshes r
                    WHERE r.tenant_id > t.tenant_id ORDER BY r.tenant_id LIMIT 1)
            FROM tenants t
            WHERE t.tenant_id IS NOT NULL
        )
        SELECT due.quotation_id, due.tenant_id, due.requested_at, due.next_attempt_at, due.attempts
        FROM tenants t
        CROSS JOIN LATERAL (
            SELECT r.*, row_number() OVER (ORDER BY r.next_attempt_at, r.quotation_id) AS place
            FROM quotations.draft_catalog_refreshes r
            WHERE r.tenant_id = t.tenant_id AND r.next_attempt_at <= {at}
            ORDER BY r.next_attempt_at, r.quotation_id
            LIMIT {PerTenant}
        ) due
        ORDER BY due.place, due.next_attempt_at
        LIMIT {BatchSize}
        """;

    // El candado de la fila es el arriendo: si el proceso muere, el rollback la deja. Borrarla ya, y no al final, hace que un cambio
    // que llegue mientras tanto espere el commit y la vuelva a insertar.
    public async Task<bool> TryTakeAsync(Guid quotationId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Taking a draft refresh needs an open transaction.");
        }

        return await dbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM quotations.draft_catalog_refreshes
            WHERE quotation_id IN (
                SELECT quotation_id FROM quotations.draft_catalog_refreshes
                WHERE quotation_id = {quotationId}
                FOR UPDATE SKIP LOCKED)
            """,
            cancellationToken) == 1;
    }

    public Task RescheduleAsync(
        DraftCatalogRefresh failed, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failed);
        return dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE quotations.draft_catalog_refreshes SET attempts = attempts + 1, next_attempt_at = {nextAttemptAt}
            WHERE quotation_id = {failed.QuotationId} AND requested_at = {failed.RequestedAt}
            """,
            cancellationToken);
    }

    public Task DiscardAsync(DraftCatalogRefresh failed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failed);
        return dbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM quotations.draft_catalog_refreshes
            WHERE quotation_id = {failed.QuotationId} AND requested_at = {failed.RequestedAt}
            """,
            cancellationToken);
    }
}
