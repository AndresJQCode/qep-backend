using Modules.Wms.Domain.Control;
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
/// <para>Riesgo T8 #3 (revisión M1): si el <c>Count</c> del muelle ya resolvió sin diferencia la novedad de esa línea corta, la mercancía sí estaba.
/// Con la tarea todavía abierta el conteo no la devuelve (su fila sigue apartada y el <c>Putaway</c> quedaría trabado con
/// <c>wms.stock.reserved</c>): la devuelve quien suelta la fila, como a una línea cancelada (<see cref="FoundByCountAsync"/>). Con la tarea ya
/// cerrada la devuelve el conteo (<c>CountVerificationHook</c>). Las dos condiciones no se cruzan: no hay doble devolución.</para>
/// </summary>
public static class CrossDockShorts
{
    /// <summary>Las asignaciones de las líneas declaradas cortas de esas tareas: lo que no se devuelve. Sin las de <paramref name="foundByCount"/>,
    /// que el conteo encontró.</summary>
    public static HashSet<Guid> MissingRows(IEnumerable<WarehouseTask> crossDocks, IReadOnlySet<Guid>? foundByCount = null)
    {
        ArgumentNullException.ThrowIfNull(crossDocks);
        return
        [
            .. crossDocks
                .Where(task => task.Type == WarehouseTaskType.CrossDock)
                .SelectMany(task => task.Lines)
                .Where(line => IsDeclaredShort(line) && line.ReservationId is not null && foundByCount?.Contains(line.Id) != true)
                .Select(line => line.ReservationId!.Value),
        ];
    }

    /// <summary>
    /// Las líneas declaradas cortas de esas tareas cuya novedad ya resolvió su <c>Count</c> sin diferencia: el sistema la aceptó
    /// (<c>ResolvedBy</c> vacío), sin <c>CountVariance</c> madre ni tarea de corrección, y con el conteo que la verificaba. Una aceptada a mano por
    /// el supervisor no cuenta: nadie confirmó que la mercancía estuviera.
    /// </summary>
    public static async Task<HashSet<Guid>> FoundByCountAsync(
        IIncidentRepository incidents, Guid tenantId, IEnumerable<WarehouseTask> crossDocks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incidents);
        ArgumentNullException.ThrowIfNull(crossDocks);
        var found = new HashSet<Guid>();
        foreach (var task in crossDocks.Where(task => task.Type == WarehouseTaskType.CrossDock && task.Lines.Any(IsDeclaredShort)))
        {
            var shortLines = task.Lines.Where(IsDeclaredShort).Select(line => line.Id).ToHashSet();
            foreach (var incident in await incidents.ListBySourceTaskAsync(tenantId, task.Id, cancellationToken))
            {
                if (incident.SourceTaskLineId is { } lineId && shortLines.Contains(lineId) && WasFoundByCount(incident))
                {
                    found.Add(lineId);
                }
            }
        }

        return found;
    }

    /// <summary>Las líneas declaradas cortas de esas tareas con una novedad que todavía espera su <c>Count</c>: el id de ese conteo, para que el
    /// cierre lo bloquee y espere a que termine (orden de bloqueos: la tarea → el <c>Count</c>, como el faltante que lo enlazó).</summary>
    public static async Task<IReadOnlyList<Guid>> PendingCountsAsync(
        IIncidentRepository incidents, Guid tenantId, WarehouseTask crossDock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incidents);
        ArgumentNullException.ThrowIfNull(crossDock);
        var shortLines = crossDock.Lines.Where(IsDeclaredShort).Select(line => line.Id).ToHashSet();
        if (crossDock.Type != WarehouseTaskType.CrossDock || shortLines.Count == 0)
        {
            return [];
        }

        return
        [
            .. (await incidents.ListBySourceTaskAsync(tenantId, crossDock.Id, cancellationToken))
                .Where(incident => incident.SourceTaskLineId is { } lineId && shortLines.Contains(lineId)
                    && incident.Status is IncidentStatus.Open or IncidentStatus.InReview
                    && incident.VerificationTaskId is not null)
                .Select(incident => incident.VerificationTaskId!.Value)
                .Distinct()
                .Order(),
        ];
    }

    /// <summary>
    /// Bloquea las filas de los <c>Count</c> que todavía verifican líneas declaradas cortas de esas tareas, sin repetir y por id ascendente, para
    /// esperar a que terminen antes de mirar sus novedades (<see cref="FoundByCountAsync"/>). Lo toman todos los que sueltan la fila de una línea
    /// corta: el cierre (<see cref="OutboundCrossDockClosedHook"/>) y, riesgo T8 R-b, <c>Adjust</c> y la cancelación del pedido. Sin esto, si el
    /// conteo termina sin diferencia mientras uno de ellos cierra la tarea, el conteo ve la tarea abierta y el otro la novedad abierta, y ninguno
    /// devuelve. Orden de bloqueos: la tarea → el <c>Count</c>, antes de <c>task-seq</c>.
    /// </summary>
    public static async Task LockPendingCountsAsync(
        IIncidentRepository incidents,
        IWarehouseTaskRepository tasks,
        Guid tenantId,
        IEnumerable<WarehouseTask> crossDocks,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incidents);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(crossDocks);
        var pending = new SortedSet<Guid>();
        foreach (var task in crossDocks)
        {
            pending.UnionWith(await PendingCountsAsync(incidents, tenantId, task, cancellationToken));
        }

        foreach (var countId in pending)
        {
            await tasks.LockAsync(tenantId, countId, cancellationToken);
        }
    }

    /// <summary>
    /// La regla por fila del cierre de un <c>CrossDock</c> (spec T8 §5.5 pasos 4 y 5), la que usan <see cref="OutboundCrossDockClosedHook"/> y el
    /// <c>Adjust</c> que deja la tarea cerrada (<see cref="OutboundOrderAdjuster"/>): si la asignación de la línea sigue abierta en el muelle de la
    /// línea, se cierra y se devuelve lo que hay que soltar en el ledger; el <c>Putaway</c> de devolución, sólo si la línea se canceló o si el conteo
    /// encontró lo que la línea declaró corto (<paramref name="foundByCount"/>): en los dos casos la mercancía sigue ahí. <c>null</c> si ya no queda
    /// nada en el muelle.
    /// </summary>
    public static DockRowRelease? ReleaseAtDock(WarehouseTaskLine line, Reservation row, IReadOnlySet<Guid>? foundByCount = null)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(row);
        if (row.Status != ReservationStatus.Open || row.LocationId != line.FromLocationId.Value)
        {
            return null;
        }

        row.Close();
        var stillThere = line.CancelReason is not null || foundByCount?.Contains(line.Id) == true;
        return new DockRowRelease(
            new StockKey(row.OwnerId, line.FromLocationId.Value, row.VariantId, row.LotId?.Value, StockStatus.Available),
            row.Quantity,
            stillThere ? new ReturnStock(line.FromLocationId.Value, row.VariantId, row.LotId?.Value, null, row.Quantity) : null);
    }

    private static bool IsDeclaredShort(WarehouseTaskLine line) => line.Status == TaskLineStatus.Short && line.CancelReason is null;

    private static bool WasFoundByCount(Incident incident) =>
        incident.Status == IncidentStatus.Resolved
        && incident.Resolution == IncidentResolution.Accept
        && incident.ResolvedBy == Guid.Empty
        && incident.ParentIncidentId is null
        && incident.FollowUpTaskId is null
        && incident.VerificationTaskId is not null;
}

/// <summary>Lo que se suelta de una fila del muelle al cerrar un <c>CrossDock</c>: la clave y la cantidad del <see cref="ReservationShift"/>
/// negativo y, si la línea se canceló o el conteo la encontró, el saldo que vuelve por un <c>Putaway</c>.</summary>
public sealed record DockRowRelease(StockKey Key, decimal Quantity, ReturnStock? Return);
