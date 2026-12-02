using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Application;

/// <summary>Un turno abierto que ya llegó a su cierre, como lo lista el cierre automático (sin candados; se revalida bajo ellos).</summary>
public sealed record DueOperatorShift(Guid TenantId, Guid MemberId, Guid ShiftId, DateTimeOffset ClosesAt);

/// <summary>
/// Spec 2026-12-01 §4.6 y §5: los turnos de los operarios. Toda lectura de filas filtra por los <c>end_kind</c> y <c>end_reason</c> que este
/// build conoce (<c>KnownShiftValues</c>): una fila escrita por un pod más nuevo se salta, no lanza. Todo método de un tenant recibe el tenant.
/// </summary>
public interface IOperatorShiftRepository
{
    /// <summary>Sin rastreo: el último turno del miembro (abierto o recién cerrado), por inicio. <c>null</c> si nunca abrió uno.</summary>
    Task<OperatorShift?> FindLatestAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>
    /// Con rastreo y <c>SELECT … FOR UPDATE</c> (exige la transacción de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/>): el turno abierto
    /// del miembro, o <c>null</c>. Orden de candados: <c>task-member:{id}</c> → fila de disponibilidad → este turno.
    /// </summary>
    Task<OperatorShift?> LockOpenAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    void Add(OperatorShift shift);

    /// <summary>Spec §4.6 (S3): guarda una extensión del turno, en la transacción de quien llama.</summary>
    void AddExtension(OperatorShiftExtension extension);

    /// <summary>Sin rastreo: las extensiones de esos turnos, agrupadas por turno y en el orden en que ocurrieron. Un turno sin extensiones no
    /// viene.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<OperatorShiftExtension>>> ListExtensionsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> shiftIds, CancellationToken cancellationToken);

    /// <summary>Sin rastreo (spec §7.5): los turnos que pertenecen a <paramref name="day"/> (<c>business_day</c>, decisión 3) y se iniciaron
    /// en esa bodega, abiertos o cerrados, por inicio.</summary>
    Task<IReadOnlyList<OperatorShift>> ListOfDayAsync(Guid tenantId, Guid warehouseId, DateOnly day, CancellationToken cancellationToken);

    /// <summary>Sin rastreo: el turno abierto de cada uno de esos miembros (a lo sumo uno, <c>IX_operator_shifts_open</c>).</summary>
    Task<IReadOnlyDictionary<Guid, OperatorShift>> ListOpenAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);

    /// <summary>
    /// Spec §5.3 paso 1: hasta <paramref name="limit"/> turnos abiertos de cualquier tenant con el cierre ya cumplido en
    /// <paramref name="now"/> (<c>ends_at</c> más la tolerancia de <c>wms.settings</c> si es del horario), los que vencen primero. Sin
    /// candados: el cierre los revalida bajo el candado del operario.
    /// </summary>
    Task<IReadOnlyList<DueOperatorShift>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>El menor cierre de los turnos abiertos (con la tolerancia de ahora), o <c>null</c> si no hay ninguno.</summary>
    Task<DateTimeOffset?> NextDueAsync(CancellationToken cancellationToken);
}
