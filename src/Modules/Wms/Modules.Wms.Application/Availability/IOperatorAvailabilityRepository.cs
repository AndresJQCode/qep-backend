using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>La tarea en curso de un operario, con lo que el tablero dibuja (spec 2026-11-30 §7.3).</summary>
public sealed record OperatorTaskInProgress(Guid TaskId, string Number, WarehouseTaskType Type);

/// <summary>
/// Spec 2026-11-30 §4.3 y §7: el estado del operario, su historial y lo que el tablero y el resumen del turno leen de las tareas. Toda
/// lectura de filas filtra por los estados y motivos que este build conoce: una fila escrita por un pod más nuevo se salta, no lanza.
/// </summary>
public interface IOperatorAvailabilityRepository
{
    /// <summary>Sin rastreo. <c>null</c> = sin fila (fuera de turno).</summary>
    Task<OperatorAvailability?> FindAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Con rastreo, para cambiarla. Quien llama ya tomó el candado del operario.</summary>
    Task<OperatorAvailability?> FindForUpdateAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    void Add(OperatorAvailability availability);

    void AddEvent(OperatorAvailabilityEvent entry);

    /// <summary>Los cambios del historial del miembro entre dos instantes (inclusive), para el resumen del turno.</summary>
    Task<IReadOnlyList<ShiftChange>> ListChangesAsync(
        Guid tenantId, Guid memberId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>Las filas cuya última bodega es esa, en cualquier estado (D-9).</summary>
    Task<IReadOnlyList<OperatorAvailability>> ListOfWarehouseAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken);

    /// <summary>Las filas de esos miembros; el que no tiene fila no viene.</summary>
    Task<IReadOnlyDictionary<Guid, OperatorAvailability>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);

    /// <summary>La tarea <c>InProgress</c> de cada uno de esos miembros (hay a lo sumo una, <c>IX_tasks_member_in_progress</c>).</summary>
    Task<IReadOnlyDictionary<Guid, OperatorTaskInProgress>> ListTasksInProgressAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);

    /// <summary>Cuántas tareas cerró el miembro (hechos <c>Completed</c> con su <c>member_id</c>) con hora de servidor entre dos instantes.</summary>
    Task<int> CountCompletedTasksAsync(Guid tenantId, Guid memberId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);
}
