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
}
