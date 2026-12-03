namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-02 §5.3: las lecturas de «Mi día», sin rastreo ni candados, todas dentro del esquema <c>wms</c>. Cada una filtra por los
/// valores que este build conoce (<c>KnownTaskValues</c>, <c>KnownShiftValues</c>, <c>KnownAvailabilityValues</c>): una fila de un pod más
/// nuevo se salta, no lanza. Todo método recibe el tenant.
/// </summary>
public interface IProductivityReadQueries
{
    /// <summary>
    /// Las tareas <c>Done</c> de la bodega con <c>completed_at</c> en <c>[since, until)</c> y un tipo conocido (índice <c>IX_tasks_completed</c>),
    /// cada una con sus líneas <c>Done</c>/<c>Short</c> y sus hechos de <see cref="ProductivityCalculator.RelevantKinds"/>. Con
    /// <paramref name="signedBy"/>, sólo las que esa membresía firmó alguna vez con un <c>Completed</c> (el detalle del supervisor): a quién se
    /// acreditan lo sigue decidiendo el cálculo.
    /// </summary>
    Task<IReadOnlyList<ProductivityTask>> ListCompletedTasksAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset since, DateTimeOffset until, Guid? signedBy, CancellationToken cancellationToken);

    /// <summary>Cuántas devolvería <see cref="ListCompletedTasksAsync"/>, sin leer líneas ni hechos: el tope del supervisor.</summary>
    Task<int> CountCompletedTasksAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset since, DateTimeOffset until, Guid? signedBy, CancellationToken cancellationToken);

    /// <summary>Los turnos <b>del tenant</b> con <c>business_day</c> en <c>[fromDay, toDay]</c>, de cualquier bodega (los de otra explican
    /// <c>shiftsElsewhere</c> y deciden el día de una tarea), o sólo los de <paramref name="memberId"/>.</summary>
    Task<IReadOnlyList<TeamProductivityShift>> ListTeamShiftsAsync(
        Guid tenantId, Guid? memberId, DateOnly fromDay, DateOnly toDay, CancellationToken cancellationToken);

    /// <summary>Los turnos de esas membresías con <c>business_day</c> en <c>[fromDay, toDay]</c>, de cualquier bodega: el turno es de la persona.</summary>
    Task<IReadOnlyList<ProductivityShift>> ListShiftsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, DateOnly fromDay, DateOnly toDay, CancellationToken cancellationToken);

    /// <summary>
    /// Los cambios de disponibilidad de esas membresías con <c>occurred_at</c> en <c>[since, until]</c>, más el último anterior a
    /// <paramref name="since"/> de cada una (el estado heredado al empezar la ventana).
    /// </summary>
    Task<IReadOnlyList<ProductivityAvailabilityChange>> ListAvailabilityChangesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);
}
