using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Una línea de un documento (pedido) que pide stock: lo que el inventario básico reserva sin ubicación.</summary>
public sealed record DemandLine(
    Guid TenantId,
    Guid OwnerId,
    Guid VariantId,
    decimal Quantity,
    string DemandType,
    Guid DemandId,
    Guid DemandLineId);

/// <summary>
/// Las reservas de demanda del inventario básico (spec §5.4): por bodega, variante y dueño, <b>sin ubicación</b>, así que no tocan
/// <c>StockBalance.Reserved</c> ni frenan un movimiento. Corren en la transacción del llamador (<c>BeginTransactionAsync</c>) y cada
/// operación anota el cambio de saldo de (tenant, dueño, bodega, variante); <see cref="EnqueueChangesAsync"/> los encola, para que la
/// pantalla se entere aunque no haya asiento.
/// Sólo atienden las reservas SIN ubicación: las asignaciones por ubicación (T5) son de otro nivel.
/// </summary>
public interface IDemandReservations
{
    /// <summary>Abre la reserva de una línea. Una sola abierta por línea: abrir otra sin cerrar la anterior choca con
    /// <c>IX_reservations_open_demand</c>.</summary>
    Task OpenAsync(DemandLine line, Guid warehouseId, CancellationToken ct);

    /// <summary>Suma la cantidad a la demanda abierta de la línea: la cierra y abre una por la suma, en la bodega de esa fila. Sin abierta,
    /// la abre en <paramref name="warehouseId"/>. Guarda antes de volver, como <see cref="RestoreAsync"/>: quien busque después la
    /// abierta de la línea la encuentra.</summary>
    Task RaiseAsync(DemandLine line, Guid warehouseId, CancellationToken ct);

    /// <summary>Libera todas las reservas de demanda abiertas del documento y las guarda antes de volver, para que una reserva nueva de
    /// la misma línea no choque con la vieja.</summary>
    Task CloseAllAsync(Guid tenantId, string demandType, Guid demandId, CancellationToken ct);

    /// <summary>Consume todas las reservas de demanda abiertas del documento (la mercancía salió) y devuelve lo consumido. Si la entrega se
    /// deshace, las líneas que el ledger no movió se reabren desde ahí (<see cref="ReopenConsumedAsync"/>).</summary>
    Task<IReadOnlyList<Reservation>> ConsumeAllAsync(Guid tenantId, string demandType, Guid demandId, CancellationToken ct);

    /// <summary>Reabre la demanda de cada línea cuya última reserva quedó Consumed, con su bodega, variante y cantidad. Sin filas, nada.</summary>
    Task ReopenConsumedAsync(
        Guid tenantId, string demandType, Guid demandId, IReadOnlyCollection<Guid> demandLineIds, CancellationToken ct);

    /// <summary>T5: lo apartado por ubicación de una línea (<paramref name="covered"/>) deja de contar como demanda. Cierra la reserva de demanda
    /// abierta de la línea y abre otra por el resto (<c>cantidad - covered</c>), si queda algo: <c>Quantity</c> es inmutable. Una línea sin
    /// reserva de demanda (la de lote o serie de un pedido reservado antes de la tarjeta 945) no hace nada. Guarda antes de volver, por el
    /// índice único parcial de las abiertas.</summary>
    Task ShrinkAsync(Guid tenantId, string demandType, Guid demandId, Guid demandLineId, decimal covered, CancellationToken ct);

    /// <summary>T5d: lo apartado por ubicación de una línea (<paramref name="released"/>) se soltó (la reposición quedó corta o se canceló) y vuelve a
    /// contar como demanda: cierra la reserva de demanda abierta de la línea, si la hay, y abre otra por la suma. Una línea que nunca tuvo
    /// reserva de demanda (la de lote o serie de un pedido reservado antes de la tarjeta 945) no hace nada. Guarda antes de volver, como <see cref="ShrinkAsync"/>.</summary>
    Task RestoreAsync(Guid tenantId, string demandType, Guid demandId, Guid demandLineId, decimal released, CancellationToken ct);

    /// <summary>Pasa a la cola de la unidad de trabajo los cambios de saldo anotados por las operaciones anteriores; ésta los encola con los
    /// del ledger, ordenados y en una sola sentencia, al guardar (<see cref="IBalanceChangeQueue.Stage"/>): la cola es el último bloqueo
    /// de la transacción. Se llama antes de guardar, y sin cambios no hace nada.</summary>
    Task EnqueueChangesAsync(CancellationToken ct);
}
