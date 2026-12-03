using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>Lee <c>audit.entries</c> por el mismo <see cref="WmsDbContext"/> que las escribe (<see cref="WmsAuditRecorder"/>), acotado por
/// <c>(tenant_id, occurred_at)</c>, su único índice útil.</summary>
internal sealed class WmsProductivityAuditQueries(WmsDbContext dbContext) : IWmsProductivityAuditQueries
{
    public Task<bool> HasViewedSinceAsync(ProductivityView view, DateTimeOffset since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(view);

        var from = since.ToUniversalTime();
        // Contención de jsonb (@>): el orden de las claves y los campos de más (period) no importan.
        var key = JsonSerializer.Serialize(view.KeyFields);
        return dbContext.AuditEntries.AsNoTracking().AnyAsync(
            entry => entry.TenantId == view.TenantId
                && entry.OccurredAt >= from
                && entry.Source == WmsAuditRecorder.Source
                && entry.Action == WmsAuditActions.ProductivityViewed
                && entry.ActorId == view.ActorId
                && entry.ResourceType == view.ResourceType
                && entry.ResourceId == view.ResourceId
                && EF.Functions.JsonContains(entry.ChangedFieldsJson, key),
            cancellationToken);
    }
}
