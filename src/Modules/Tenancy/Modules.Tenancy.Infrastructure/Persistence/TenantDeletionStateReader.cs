using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

/// <summary>Spec 2026-12-09 §2.5: cualquier fila de <c>tenancy.tenant_deletions</c> de la empresa, en cualquier estado. Sin caché.
/// Las abiertas las cubre el índice parcial <c>IX_tenant_deletions_tenant_id_open</c>; las <c>Completed</c> se leen por barrido de
/// una tabla mínima (una fila por eliminación pedida). Se llama <c>…Reader</c> porque <see cref="TenantDeletionState"/> ya es el
/// registro que lee la consola del operador.</summary>
internal sealed class TenantDeletionStateReader(TenancyDbContext dbContext) : ITenantDeletionState
{
    public Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var id = new TenantId(tenantId);
        return dbContext.TenantDeletions.AsNoTracking().AnyAsync(deletion => deletion.TenantId == id, cancellationToken);
    }
}
