using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.Persistence;

namespace Modules.Storage.Infrastructure;

/// <summary>
/// Spec 2026-12-08 §2.7: borra los archivos de la empresa, en cualquier estado, primero de R2 y después de la base, por lotes. Un
/// fallo de R2 sube antes de borrar las filas del lote, así que el reintento sabe qué falta.
/// </summary>
internal sealed class StorageTenantDataPurger(StorageDbContext dbContext, FileObjectPurge fileObjectPurge) : ITenantDataPurger
{
    private const int BatchSize = 100;

    public string Source => "storage";

    public int Stage => TenantDataPurgeStage.Default;

    // file_variants cae con su archivo por FK en cascada y no tiene columna de empresa.
    public IReadOnlyCollection<TenantDataTable> Tables { get; } = [new("storage", "file_resources")];

    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var files = await dbContext.FileResources.CountAsync(
            resource => resource.TenantId == tenantId
                && resource.Status != FileResourceStatus.Deleted
                && resource.Status != FileResourceStatus.Purged,
            cancellationToken);
        return TenantDataCounts.Zero with { Files = files };
    }

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var purged = 0;
        while (true)
        {
            var batch = await dbContext.FileResources
                .Include(resource => resource.Variants)
                .Where(resource => resource.TenantId == tenantId)
                .OrderBy(resource => resource.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                return purged;
            }

            foreach (var resource in batch)
            {
                await fileObjectPurge.DeleteAllObjectsAsync(resource, cancellationToken);
            }

            dbContext.FileResources.RemoveRange(batch);
            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
            purged += batch.Count;
        }
    }
}
