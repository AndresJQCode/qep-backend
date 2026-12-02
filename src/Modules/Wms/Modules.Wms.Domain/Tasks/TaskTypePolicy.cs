using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Domain.Tasks;

/// <summary>Lo que cambia de un tipo de tarea a otro (spec 2026-11-26 §6.2). Un tipo nuevo entra en cada uno de estos métodos.</summary>
public static class TaskTypePolicy
{
    /// <summary>Cuánto tiempo «Siguiente tarea» no vuelve a ofrecerle a una persona la que saltó (DA-33).</summary>
    public static readonly TimeSpan SkipCooldown = TimeSpan.FromMinutes(15);

    public static int DefaultPriority(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Count => 3,
        WarehouseTaskType.Putaway or WarehouseTaskType.Pack => 5,
        // DA-10 y T8 §5.4: Stage 6 → CrossDock 6 → Putaway 5.
        WarehouseTaskType.Stage or WarehouseTaskType.CrossDock => 6,
        // T7 §5.10: la Exchange corrige un pick, con su misma prioridad.
        WarehouseTaskType.Pick or WarehouseTaskType.Exchange => 7,
        WarehouseTaskType.Replenish => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Cuánto dura un reclamo sin latido ni confirmación. Un conteo dura más: el operario cuenta, y recuenta, en la
    /// ubicación.</summary>
    public static TimeSpan LeaseDuration(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Putaway or WarehouseTaskType.Replenish or WarehouseTaskType.Pick
            or WarehouseTaskType.Stage or WarehouseTaskType.Exchange or WarehouseTaskType.CrossDock => TimeSpan.FromMinutes(15),
        WarehouseTaskType.Count or WarehouseTaskType.Pack => TimeSpan.FromMinutes(30),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Si se puede confirmar en un destino distinto del planeado, con motivo. Un <c>Pick</c> no tiene destino planeado: lo escoge
    /// al entregar, entre estaciones de empaque, y eso no es un «override».</summary>
    public static bool AllowsDestinationOverride(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Putaway => true,
        WarehouseTaskType.Count or WarehouseTaskType.Replenish or WarehouseTaskType.Pick or WarehouseTaskType.Pack
            or WarehouseTaskType.Stage or WarehouseTaskType.Exchange or WarehouseTaskType.CrossDock => false,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Por qué razón mueve stock una tarea de ese tipo. Un conteo no mueve nada: el movimiento lo hace el ajuste que él
    /// propone, ya aprobado (por eso lanza).</summary>
    public static MovementReason MovementReasonOf(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Exchange => MovementReason.InternalMove,
        WarehouseTaskType.Putaway => MovementReason.Putaway,
        WarehouseTaskType.Replenish => MovementReason.Replenish,
        WarehouseTaskType.Pick => MovementReason.Pick,
        WarehouseTaskType.Pack => MovementReason.Pack,
        WarehouseTaskType.Stage => MovementReason.Stage,
        WarehouseTaskType.CrossDock => MovementReason.CrossDock,
        WarehouseTaskType.Count => throw new ArgumentOutOfRangeException(nameof(type), "A count never moves stock."),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Si la línea se cierra contando (<c>count</c>) en vez de confirmando un movimiento (<c>confirm</c>, <c>short</c>).
    /// Un tipo nuevo decide aquí con cuál de las dos acciones cierra sus líneas. Un <c>Pick</c> no cuenta; tampoco confirma: toma y entrega
    /// (<see cref="IsTwoStep"/>).</summary>
    public static bool ConfirmsByCount(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Putaway or WarehouseTaskType.Replenish or WarehouseTaskType.Pick
            or WarehouseTaskType.Pack or WarehouseTaskType.Stage or WarehouseTaskType.Exchange or WarehouseTaskType.CrossDock => false,
        WarehouseTaskType.Count => true,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>El estado con que el stock queda en el destino. Un movimiento lo conserva; el almacenamiento dirigido es lo que vuelve
    /// disponible lo recibido (D-04 del diseño general): sin esto el stock llegaría al bin todavía <c>Received</c> y nunca sería
    /// <c>pickable</c>. Lo usan los tres sitios que arman un <c>LedgerEntry</c> desde una línea (<c>confirm</c>, <c>short</c> y aceptar
    /// un <c>SyncConflict</c>). Un tipo nuevo decide aquí. Un <c>Pick</c> mueve una asignación, que sólo viaja <c>Available</c>.</summary>
    public static StockStatus DestinationStatus(WarehouseTaskType type, StockStatus lineStatus) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Count or WarehouseTaskType.Exchange => lineStatus,
        WarehouseTaskType.Putaway or WarehouseTaskType.Replenish or WarehouseTaskType.Pick or WarehouseTaskType.Pack
            or WarehouseTaskType.Stage or WarehouseTaskType.CrossDock => StockStatus.Available,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Spec T7 §5.4 (tabla de políticas): como <see cref="DestinationStatus(WarehouseTaskType, StockStatus)"/>, pero sabiendo el rol del
    /// destino. Una <c>Exchange</c> que devuelve lo equivocado a una ubicación de cuarentena («pasando por control», §5.10) lo deja en
    /// <c>Quarantine</c>; los demás tipos no miran el rol.</summary>
    public static StockStatus DestinationStatus(WarehouseTaskType type, StockStatus lineStatus, LocationRole destinationRole) =>
        type == WarehouseTaskType.Exchange && destinationRole == LocationRole.Quarantine
            ? StockStatus.Quarantine
            : DestinationStatus(type, lineStatus);

    /// <summary>Si otras tareas pueden esperar a una de este tipo (spec T5 §5.7): sólo entonces quien la cierra bloquea antes a sus
    /// dependientes, y los demás tipos no pagan la consulta. <c>Replenish</c> hoy; <c>Pick</c> cuando llegue su dependiente real, el
    /// <c>Pack</c> de T7. Un tipo nuevo decide aquí.</summary>
    public static bool CanHaveDependents(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Replenish => true,
        WarehouseTaskType.Move or WarehouseTaskType.Putaway or WarehouseTaskType.Count or WarehouseTaskType.Pick
            or WarehouseTaskType.Pack or WarehouseTaskType.Stage or WarehouseTaskType.Exchange or WarehouseTaskType.CrossDock => false,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Spec T6 §5.3: si el tipo se hace en dos pasos (tomar del bin a <c>HANDLING</c>, entregar en el destino). Es lo único que
    /// mira el dominio para las reglas de stock en mano. Un tipo nuevo decide aquí.</summary>
    public static bool IsTwoStep(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Pick => true,
        WarehouseTaskType.Move or WarehouseTaskType.Count or WarehouseTaskType.Putaway or WarehouseTaskType.Replenish
            or WarehouseTaskType.Pack or WarehouseTaskType.Stage or WarehouseTaskType.Exchange or WarehouseTaskType.CrossDock => false,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}
