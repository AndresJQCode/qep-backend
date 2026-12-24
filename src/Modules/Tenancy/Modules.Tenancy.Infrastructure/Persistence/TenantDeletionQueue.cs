using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

/// <summary>
/// La cola de <see cref="TenantDeletionWorker"/> sobre <c>tenancy.tenant_deletions</c>, por SQL. El reclamo es una sentencia que se
/// commitea sola y da un solo ganador entre réplicas, con el lease del intento que consume
/// (<see cref="TenantDeletionWorker.Leases"/>). Los estados van por nombre, como los guarda la conversión de EF.
/// </summary>
internal sealed class TenantDeletionQueue(TenancyDbContext dbContext) : ITenantDeletionQueue
{
    // Un solo arreglo para el parámetro del reclamo (CA1861).
    private static readonly TimeSpan[] LeaseArray = [.. TenantDeletionWorker.Leases];

    private static readonly string Running = nameof(TenantDeletionStatus.Running);

    private static readonly string Failed = nameof(TenantDeletionStatus.Failed);

    private static readonly string Completed = nameof(TenantDeletionStatus.Completed);

    public async Task<IReadOnlyList<Guid>> ListPendingAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
        await dbContext.TenantDeletions.AsNoTracking()
            .Where(deletion => deletion.Status == TenantDeletionStatus.Running
                && (deletion.LeaseUntil == null || deletion.LeaseUntil < now))
            .OrderBy(deletion => deletion.Id)
            .Select(deletion => deletion.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    // SKIP LOCKED: una réplica que está cerrando la eliminación tiene su fila tomada; saltarla es lo correcto, está terminando.
    public async Task<int?> TryClaimAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var leases = LeaseArray;
        var rows = await dbContext.Database.SqlQuery<ClaimRow>(
            $"""
            WITH claimable AS (
                SELECT id FROM tenancy.tenant_deletions
                 WHERE id = {id} AND status = {Running} AND (lease_until IS NULL OR lease_until < {now})
                   FOR UPDATE SKIP LOCKED)
            UPDATE tenancy.tenant_deletions deletion
               SET lease_until = {now} + ({leases})[LEAST(deletion.attempts + 1, cardinality({leases}))],
                   attempts = deletion.attempts + 1
              FROM claimable
             WHERE deletion.id = claimable.id
            RETURNING deletion.attempts AS "Attempts"
            """).ToListAsync(cancellationToken);
        return rows.Count == 1 ? rows[0].Attempts : null;
    }

    public Task MarkFailedAsync(Guid id, string lastError, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE tenancy.tenant_deletions
               SET status = {Failed}, last_error = {lastError}
             WHERE id = {id} AND status = {Running}
            """,
            cancellationToken);

    public async Task<IReadOnlyList<TenantOutboxPurgeClaim>> ClaimOutboxPurgesAsync(
        DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var next = now + TenantDeletion.OutboxPurgeDelay;
        return await dbContext.Database.SqlQuery<TenantOutboxPurgeClaim>(
            $"""
            WITH claimable AS (
                SELECT id FROM tenancy.tenant_deletions
                 WHERE status = {Completed} AND outbox_purge_due_at <= {now}
                 ORDER BY outbox_purge_due_at
                 LIMIT {limit}
                   FOR UPDATE SKIP LOCKED)
            UPDATE tenancy.tenant_deletions deletion
               SET outbox_purge_due_at = {next}
              FROM claimable
             WHERE deletion.id = claimable.id
            RETURNING deletion.id AS "DeletionId", deletion.tenant_id AS "TenantId"
            """).ToListAsync(cancellationToken);
    }

    public Task FinishOutboxPurgeAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync(
            $"UPDATE tenancy.tenant_deletions SET outbox_purge_due_at = NULL WHERE id = {id}",
            cancellationToken);

    private sealed record ClaimRow(int Attempts);
}
