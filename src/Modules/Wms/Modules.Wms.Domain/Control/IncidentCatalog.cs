namespace Modules.Wms.Domain.Control;

/// <summary>El catálogo cerrado de novedades (spec 2026-11-26 §8.2 y §8.3, DA-42 a DA-49): qué resoluciones admite cada tipo, cuál
/// se puede rechazar, cuál pide una verificación y qué tipos puede declarar un operario. Un tipo nuevo sin fila aquí rompe
/// <c>IncidentCatalogTests.EveryTypeHasAnEntry</c>.</summary>
public static class IncidentCatalog
{
    private static readonly HashSet<IncidentResolution> AcceptOnly = [IncidentResolution.Accept];

    private static readonly HashSet<IncidentResolution> IntoStockOnly = [IncidentResolution.AcceptIntoStock];

    private static readonly HashSet<IncidentResolution> NoResolution = [];

    private static readonly HashSet<IncidentResolution> QuarantinedGoods = [IncidentResolution.AcceptIntoStock, IncidentResolution.ReturnToSupplier];

    private static readonly HashSet<IncidentResolution> DamagedGoods =
        [IncidentResolution.ReturnToSupplier, IncidentResolution.WriteOff, IncidentResolution.Accept];

    private static readonly HashSet<IncidentResolution> LotCompletion = [IncidentResolution.CompleteLot];

    private static readonly HashSet<IncidentType> OnAMove = [IncidentType.ShortMove, IncidentType.LocationMismatch];

    // Un almacenamiento dirigido declara la diferencia del muelle (D-3); el bin lleno no pasa por short: tiene su propia acción.
    private static readonly HashSet<IncidentType> OnAPutaway = [IncidentType.QtyMismatch];

    // Un picking declara el faltante del bin o que la ubicación no era la que decía la línea (spec T6 §5.5.2).
    private static readonly HashSet<IncidentType> OnAPick = [IncidentType.ShortPick, IncidentType.LocationMismatch];

    // Un empaque declara lo que falta de la línea (spec T7 §5.4 paso 5).
    private static readonly HashSet<IncidentType> OnAPack = [IncidentType.PackShort];

    private static readonly HashSet<IncidentType> NoType = [];

    // Spec T7 §5.5 (D-5): el cambio del pedido se acepta (sigue) o se ajusta (rehace la foto).
    private static readonly HashSet<IncidentResolution> OrderChange = [IncidentResolution.Accept, IncidentResolution.Adjust];

    /// <summary>Los tipos que se pueden reportar sueltos, sin una línea de tarea (DA-49).</summary>
    public static IReadOnlySet<IncidentType> DeclarableStandalone { get; } =
        new HashSet<IncidentType> { IncidentType.UnreadableLabel, IncidentType.LocationMismatch, IncidentType.PackOver };

    /// <summary>Las resoluciones que un supervisor puede dar. <c>CountVariance</c> no tiene: la cierra su ajuste.</summary>
    public static IReadOnlySet<IncidentResolution> ResolutionsOf(IncidentType type) => type switch
    {
        IncidentType.ShortMove or IncidentType.LocationMismatch or IncidentType.UnreadableLabel or IncidentType.ShortPick => AcceptOnly,
        IncidentType.LocationFull or IncidentType.QtyMismatch => AcceptOnly,
        IncidentType.SyncConflict => IntoStockOnly,
        IncidentType.CountVariance => NoResolution,
        IncidentType.OverReceipt or IncidentType.UnexpectedItem => QuarantinedGoods,
        IncidentType.DamagedOnReceipt => DamagedGoods,
        IncidentType.ShortReceipt => AcceptOnly,
        IncidentType.LotMissing => LotCompletion,
        IncidentType.LateCount => IntoStockOnly,
        IncidentType.PackShort or IncidentType.PackOver => AcceptOnly,
        IncidentType.OrderChanged => OrderChange,
        // T7 §6.2: la cierra su Exchange (Accept del sistema) o el supervisor a mano, sin Exchange terminada.
        IncidentType.WrongItemPicked => AcceptOnly,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The incident type has no catalog entry."),
    };

    /// <summary>Se rechazan las que no pusieron nada en el ledger, así que descartarlas no deja nada por deshacer: <c>SyncConflict</c>,
    /// <c>LotMissing</c> (spec T3a §12 B3) y <c>LateCount</c> (§5.4). Las de cuarentena y daño ya movieron stock: se resuelven.</summary>
    public static bool CanBeRejected(IncidentType type) => type switch
    {
        IncidentType.SyncConflict or IncidentType.LotMissing or IncidentType.LateCount => true,
        IncidentType.ShortMove or IncidentType.LocationMismatch or IncidentType.UnreadableLabel or IncidentType.CountVariance
            or IncidentType.OverReceipt or IncidentType.UnexpectedItem or IncidentType.DamagedOnReceipt or IncidentType.ShortReceipt
            or IncidentType.LocationFull or IncidentType.QtyMismatch or IncidentType.ShortPick
            or IncidentType.PackShort or IncidentType.PackOver or IncidentType.OrderChanged or IncidentType.WrongItemPicked => false,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The incident type has no catalog entry."),
    };

    /// <summary>Si la novedad pide un conteo ciego de verificación de la ubicación. <c>WrongItemPicked</c> no: sus conteos los pide
    /// <c>wrong-item</c> sólo cuando el ledger no respalda el origen de lo equivocado (D-18).</summary>
    public static bool RequestsVerification(IncidentType type) => type switch
    {
        IncidentType.ShortMove or IncidentType.LocationMismatch or IncidentType.LocationFull or IncidentType.QtyMismatch
            or IncidentType.ShortPick or IncidentType.PackShort or IncidentType.PackOver => true,
        IncidentType.UnreadableLabel or IncidentType.CountVariance or IncidentType.SyncConflict
            or IncidentType.OverReceipt or IncidentType.UnexpectedItem or IncidentType.DamagedOnReceipt
            or IncidentType.ShortReceipt or IncidentType.LotMissing or IncidentType.LateCount or IncidentType.OrderChanged
            or IncidentType.WrongItemPicked => false,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The incident type has no catalog entry."),
    };

    /// <summary>Las seis novedades de recepción (spec T3a §5.4): las que la compuerta de <c>receiving_enabled</c> protege y las que
    /// <c>close</c> mira.</summary>
    public static bool IsReceiving(IncidentType type) => type is
        IncidentType.OverReceipt or IncidentType.UnexpectedItem or IncidentType.DamagedOnReceipt
        or IncidentType.ShortReceipt or IncidentType.LotMissing or IncidentType.LateCount;

    /// <summary>Los tipos que el operario declara al reportar un faltante en una línea. Recibe el tipo de la tarea <b>por nombre</b>:
    /// <c>Control</c> no ve <c>Tasks</c> (<c>DomainAreasOnlyDependDownwards</c>).</summary>
    public static IReadOnlySet<IncidentType> DeclarableOnShort(string taskType)
    {
        ArgumentNullException.ThrowIfNull(taskType);
        return taskType switch
        {
            // T7 §6.2: una Exchange declara como un movimiento.
            // T8 §5.4: un CrossDock lleva una asignación desde el muelle, como un Replenish.
            "Move" or "Replenish" or "Exchange" or "CrossDock" => OnAMove,
            "Putaway" => OnAPutaway,
            "Pick" => OnAPick,
            "Pack" => OnAPack,
            _ => NoType,
        };
    }

    /// <summary>Spec T7 §5.4 «Cierre del <c>Pack</c>»: la novedad abierta que impide terminar la tarea de la que nació. Un faltante ya dejó
    /// su línea <c>Short</c> y lo verifica su <c>Count</c>: no bloquea. Un producto equivocado sí (§5.10).</summary>
    public static bool BlocksTheTask(IncidentType type) => type is IncidentType.OrderChanged or IncidentType.WrongItemPicked;
}
