using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.Persistence;
using Modules.Storage.Infrastructure.UnreferencedFiles;
using Modules.Tenancy.Application;

namespace Modules.Storage.Infrastructure.HrDocuments;

/// <summary>
/// Spec 2026-11-28 («Diseño propuesto», 3): recoge los PDF de RRHH que ya quedaron huérfanos, los que Hr soltó antes de que sus caminos
/// publicaran el aviso (<c>hr.employee.documents-released.v1</c>) y las subidas que nunca se guardaron en un registro. Toma los
/// <c>HrDocument</c> <c>Available</c> de más de 24 h, le pregunta por tenant a Hr cuáles siguen en uso (<see cref="IHrDocumentReferences"/>)
/// y manda el resto, en lotes de 100, a <see cref="HrDocumentPurge"/>: la misma purga que corre el consumidor del aviso, con sus dos
/// preguntas a Hr, la marca confirmada y el borrado en R2. Las 24 horas evitan llevarse un PDF recién subido que todavía no se guardó.
/// </summary>
/// <remarks>
/// Lo corre <see cref="UnreferencedFileSweepWorker"/> como un barrido más (la primera vez, diez minutos después de arrancar, y luego cada
/// día) y es idempotente: una segunda pasada no encuentra lo que la primera purgó. No marca «ya corrió»: el repo no tiene ese mecanismo
/// (los backfills, como <c>CustomerPhoneBackfillWorker</c>, corren en cada arranque y convergen), y sumar uno exige una tabla nueva.
/// Falla cerrado: si Hr no responde por un tenant, no se purga nada de ese tenant en esa página; una purga que falla se registra y el
/// barrido sigue, y la próxima pasada la reintenta.
/// <para>Con la eliminación de la empresa pedida no purga nada (tarjeta 623): no pasa por <c>UnreferencedFileReleaser</c>, así que lleva su
/// propia pregunta. Va acá y no en <see cref="HrDocumentPurge"/>, que también usa el consumidor de un retiro ya pedido, eximido.</para>
/// </remarks>
internal sealed partial class HrDocumentOrphanSweep(
    StorageDbContext dbContext,
    IHrDocumentReferences references,
    HrDocumentPurge purge,
    ITenantDeletionState deletionState,
    ILogger<HrDocumentOrphanSweep> logger) : IUnreferencedFileSweep
{
    internal const int BatchSize = 100;

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "HR document orphan sweep found {Orphans} orphan PDFs older than 24 h and sent them to purge.")]
    private static partial void LogFinished(ILogger logger, int orphans);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "HR document orphan sweep could not ask which PDFs tenant {TenantId} still references; its files are kept.")]
    private static partial void LogReferencesFailed(ILogger logger, Exception exception, Guid tenantId);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "HR document orphan sweep could not purge {Count} PDFs of tenant {TenantId}; the next sweep retries them.")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception, int count, Guid tenantId);

    public FileOwnerType OwnerType => FileOwnerType.HrDocument;

    /// <returns>Cuántos huérfanos mandó a purgar. La purga misma decide cada archivo: uno que Hr volvió a usar entretanto se queda.</returns>
    public async Task<int> SweepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = (now - UnreferencedFileSweep.Grace).ToUniversalTime();
        var orphans = 0;
        Candidate? after = null;
        while (true)
        {
            var page = await ListAsync(cutoff, after, cancellationToken);
            if (page.Count == 0)
            {
                break;
            }

            after = page[^1];
            foreach (var tenant in page.GroupBy(candidate => candidate.TenantId))
            {
                orphans += await SweepTenantAsync(tenant.Key, [.. tenant.Select(candidate => candidate.Id)], cancellationToken);
            }
        }

        LogFinished(logger, orphans);
        return orphans;
    }

    private async Task<int> SweepTenantAsync(Guid tenantId, IReadOnlyList<Guid> fileIds, CancellationToken cancellationToken)
    {
        IReadOnlySet<Guid> referenced;
        try
        {
            referenced = await references.FindReferencedAsync(tenantId, fileIds, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogReferencesFailed(logger, exception, tenantId);
            return 0;
        }

        IReadOnlyList<Guid> orphans = [.. fileIds.Where(id => !referenced.Contains(id))];
        if (orphans.Count == 0)
        {
            return 0;
        }

        try
        {
            if (await deletionState.IsDeletionRequestedAsync(tenantId, cancellationToken))
            {
                return 0;
            }

            // Nadie espera un aviso del outbox acá: no hay mensaje que marcar.
            await purge.PurgeAsync(tenantId, orphans, () => Task.CompletedTask, cancellationToken);
            return orphans.Count;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogPurgeFailed(logger, exception, orphans.Count, tenantId);
            return 0;
        }
    }

    // Keyset (created_at, id): la purga saca los archivos del conjunto, pero los que Hr usa se quedan y son los más viejos; sin cursor, la
    // página siempre sería la de ellos.
    private async Task<IReadOnlyList<Candidate>> ListAsync(DateTimeOffset cutoff, Candidate? after, CancellationToken cancellationToken)
    {
        var owner = nameof(FileOwnerType.HrDocument);
        var available = nameof(FileResourceStatus.Available);
        return after is null
            ? await dbContext.Database.SqlQuery<Candidate>($"""
                SELECT tenant_id AS "TenantId", id AS "Id", created_at AS "CreatedAt"
                FROM storage.file_resources
                WHERE owner_type = {owner} AND status = {available} AND created_at < {cutoff}
                ORDER BY created_at, id
                LIMIT {BatchSize}
                """).ToListAsync(cancellationToken)
            : await dbContext.Database.SqlQuery<Candidate>($"""
                SELECT tenant_id AS "TenantId", id AS "Id", created_at AS "CreatedAt"
                FROM storage.file_resources
                WHERE owner_type = {owner} AND status = {available} AND created_at < {cutoff}
                  AND (created_at, id) > ({after.CreatedAt.ToUniversalTime()}, {after.Id})
                ORDER BY created_at, id
                LIMIT {BatchSize}
                """).ToListAsync(cancellationToken);
    }

    private sealed record Candidate(Guid TenantId, Guid Id, DateTimeOffset CreatedAt);
}
