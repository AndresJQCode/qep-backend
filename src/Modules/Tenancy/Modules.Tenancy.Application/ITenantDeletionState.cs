namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-09 §2.5: la guarda de eliminación que un webhook o un trabajo en cola consulta antes de escribir filas de una
/// empresa. Pregunta por la solicitud y no por el estado de la empresa: inactivarla no debe descartar nada, y una empresa ya
/// eliminada no tiene fila en <c>tenancy.tenants</c> (<see cref="ITenantDirectory.GetStatusAsync"/> daría <c>null</c>, que es el
/// tenant simulado del stub). <c>tenancy.tenant_deletions</c> sí le sobrevive. Puerto aparte de <see cref="ITenantDirectory"/>
/// porque ese tiene unos 20 dobles de prueba que no lo usan. Sin caché, a propósito: una caché de 60 s es justo la ventana en
/// que el webhook escribiría.
/// </summary>
public interface ITenantDeletionState
{
    /// <summary><c>true</c> si la empresa tiene una eliminación solicitada (<c>Running</c>, <c>Failed</c> o <c>Completed</c>). Un
    /// <c>Failed</c> no tiene vuelta atrás (sólo se reintenta, <c>TenantDeletionGuard</c> bloquea reactivar), y un
    /// <c>Completed</c> es una empresa que ya no existe.</summary>
    Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken);
}
