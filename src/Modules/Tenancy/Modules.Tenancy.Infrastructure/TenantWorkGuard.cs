using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure;

/// <summary>
/// Las guardas de los workers periódicos (tarjeta 594) sobre los puertos que ya existen: la eliminación pedida
/// (<see cref="ITenantDeletionState"/>, spec 2026-12-09 §2.5) y los módulos efectivos (<see cref="ITenantModules"/>). Cada pregunta va a la
/// base, sin caché entre scopes (<see cref="ITenantModules"/> memoiza dentro de un mismo scope, que dura lo que una pregunta del recorrido):
/// una caché que sobreviva al scope es justo la ventana en que el worker escribiría. Un tenant sin fila (<c>null</c>, el
/// del stub de desarrollo) no bloquea, igual que <see cref="TenantModuleGuard"/>.
/// </summary>
internal sealed class TenantWorkGuard(ITenantDeletionState deletionState, ITenantModules modules) : ITenantWorkGuard
{
    public Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken) =>
        deletionState.IsDeletionRequestedAsync(tenantId, cancellationToken);

    public async Task<bool> IsModuleEnabledAsync(Guid tenantId, string moduleKey, CancellationToken cancellationToken)
    {
        // Parse lanza con una clave que no existe: un worker con la clave mal escrita falla a la vista y no corre sin guarda.
        var key = TenantModuleKey.Parse(moduleKey);
        var set = await modules.FindAsync(tenantId, cancellationToken);
        return set is null || set.IsEnabled(key);
    }
}
