using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>La tarea en curso de un operario, con lo que el tablero dibuja (spec 2026-11-30 §7.3).</summary>
public sealed record OperatorTaskInProgress(Guid TaskId, string Number, WarehouseTaskType Type);

/// <summary>Spec 2026-11-30 §7.3 (R4): la oferta automática pendiente de un operario, con su plazo.</summary>
public sealed record OperatorPendingOffer(Guid TaskId, string Number, WarehouseTaskType Type, DateTimeOffset ExpiresAt);

/// <summary>
/// Spec 2026-11-30 §4.3 y §7: el estado del operario, su historial y lo que el tablero y el resumen del turno leen de las tareas. Toda
/// lectura de filas filtra por los estados y motivos que este build conoce: una fila escrita por un pod más nuevo se salta, no lanza.
/// </summary>
public interface IOperatorAvailabilityRepository
{
    /// <summary>Sin rastreo. <c>null</c> = sin fila (fuera de turno).</summary>
    Task<OperatorAvailability?> FindAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>
    /// Con rastreo, para cambiarla, y con <c>SELECT … FOR UPDATE</c> (exige la transacción de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>).
    /// Revisión I-2: el barrido de señal toma la fila igual y escribe <c>signal_lost_at</c>; leída sin candado, quien la cambia veía la versión
    /// de antes del barrido y EF no reescribía la columna que el dominio limpió, así que un operario conectado quedaba «Sin señal». Con el
    /// candado espera al barrido y ve su commit. Orden: <c>task-member:{id}</c> (si quien llama lo toma) → esta fila → tareas.
    /// </summary>
    Task<OperatorAvailability?> LockForUpdateAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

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

    /// <summary>Spec §7.3 (R4): la oferta automática pendiente de cada uno de esos miembros (tarea <c>Assigned</c> a él con
    /// <c>offer_expires_at</c>; el motor hace a lo sumo una por persona).</summary>
    Task<IReadOnlyDictionary<Guid, OperatorPendingOffer>> ListPendingOffersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);

    /// <summary>Cuántas tareas cerró el miembro (hechos <c>Completed</c> con su <c>member_id</c>) con hora de servidor entre dos instantes.</summary>
    Task<int> CountCompletedTasksAsync(Guid tenantId, Guid memberId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-30 §6.3 (R3): hasta <paramref name="limit"/> filas, de cualquier tenant, en turno, todavía con señal y sin una desde
    /// hace más que el umbral de su tenant (<c>wms.settings.signal_lost_minutes</c>, 10 sin fila). Las deja bloqueadas y rastreadas por la
    /// transacción (exige la de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>), con <c>SKIP LOCKED</c>: dos réplicas se reparten filas
    /// distintas. Las más viejas primero.
    /// </summary>
    Task<IReadOnlyList<OperatorAvailability>> LockSignalSweepAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>Cuándo vence la siguiente: la menor <c>signal_seen_at</c> + umbral de las filas en turno y con señal; <c>null</c> si no hay.</summary>
    Task<DateTimeOffset?> NextSignalDueAsync(CancellationToken cancellationToken);
}
