using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Riesgo T8 #4: una línea de un <c>CrossDock</c> que el operario declaró corta (<c>Short</c> sin motivo de cancelación) no encontró su mercancía,
/// pero su asignación sigue abierta en el muelle hasta que la tarea cierre. Soltar esa fila es correcto; devolverla con un <c>Putaway</c>, no: no
/// está, y la diferencia la verifica el <c>Count</c> del muelle (DA-18). Una línea cancelada con algo movido también queda <c>Short</c> (DA-35),
/// pero con su motivo, y su mercancía sí sigue en el muelle: por eso se distingue por el motivo y no por el estado, como el cierre
/// (<see cref="OutboundCrossDockClosedHook"/>).
/// </summary>
public static class CrossDockShorts
{
    /// <summary>Las asignaciones de las líneas declaradas cortas de esas tareas: lo que no se devuelve.</summary>
    public static HashSet<Guid> MissingRows(IEnumerable<WarehouseTask> crossDocks)
    {
        ArgumentNullException.ThrowIfNull(crossDocks);
        return
        [
            .. crossDocks
                .Where(task => task.Type == WarehouseTaskType.CrossDock)
                .SelectMany(task => task.Lines)
                .Where(line => line.Status == TaskLineStatus.Short && line.CancelReason is null && line.ReservationId is not null)
                .Select(line => line.ReservationId!.Value),
        ];
    }

    /// <summary>
    /// La regla por fila del cierre de un <c>CrossDock</c> (spec T8 §5.5 pasos 4 y 5), la que usan <see cref="OutboundCrossDockClosedHook"/> y el
    /// <c>Adjust</c> que deja la tarea cerrada (<see cref="OutboundOrderAdjuster"/>): si la asignación de la línea sigue abierta en el muelle de la
    /// línea, se cierra y se devuelve lo que hay que soltar en el ledger; el <c>Putaway</c> de devolución, sólo si la línea se canceló (la mercancía
    /// sigue ahí). <c>null</c> si ya no queda nada en el muelle.
    /// </summary>
    public static DockRowRelease? ReleaseAtDock(WarehouseTaskLine line, Reservation row)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(row);
        if (row.Status != ReservationStatus.Open || row.LocationId != line.FromLocationId.Value)
        {
            return null;
        }

        row.Close();
        return new DockRowRelease(
            new StockKey(row.OwnerId, line.FromLocationId.Value, row.VariantId, row.LotId?.Value, StockStatus.Available),
            row.Quantity,
            line.CancelReason is null ? null : new ReturnStock(line.FromLocationId.Value, row.VariantId, row.LotId?.Value, null, row.Quantity));
    }
}

/// <summary>Lo que se suelta de una fila del muelle al cerrar un <c>CrossDock</c>: la clave y la cantidad del <see cref="ReservationShift"/>
/// negativo y, si la línea se canceló, el saldo que vuelve por un <c>Putaway</c>.</summary>
public sealed record DockRowRelease(StockKey Key, decimal Quantity, ReturnStock? Return);
