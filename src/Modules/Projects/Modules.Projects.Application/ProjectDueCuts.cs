namespace Modules.Projects.Application;

/// <summary>
/// Qué corte mensual de cada proyecto ya se atendió (spec 2026-12-23, tarjeta 653), haya nacido borrador o no. No se deduce de los cobros: un
/// borrador se puede borrar y un corte sin horas no deja ninguno.
/// </summary>
public interface IProjectBillingCutMarks
{
    /// <summary>Deja atendido el corte <paramref name="cutOn"/> y todos los anteriores. <c>true</c> sólo para quien mueve la marca: con la misma
    /// fecha o una anterior no cambia nada. Se confirma con la transacción en curso, si la hay.</summary>
    Task<bool> TryHandleAsync(Guid tenantId, Guid projectId, DateOnly cutOn, DateTimeOffset now, CancellationToken cancellationToken);
}
