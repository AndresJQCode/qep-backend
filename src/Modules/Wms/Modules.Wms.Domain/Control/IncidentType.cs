namespace Modules.Wms.Domain.Control;

/// <summary>Qué clase de novedad es (spec 2026-11-26 §8.1). Se persiste por nombre; no se renombra. Un tipo nuevo necesita su fila en
/// <see cref="IncidentCatalog"/>, su valor en <c>CK_incidents_type</c> (migración) y su propio corte.</summary>
public enum IncidentType
{
    ShortMove,
    LocationMismatch,
    UnreadableLabel,
    CountVariance,
    SyncConflict,

    /// <summary>Lo contado <c>Good</c> por encima de lo que faltaba de la línea: queda en <c>(REC, Quarantine)</c> (spec T3a §5.4).</summary>
    OverReceipt,

    /// <summary>Lo contado de una variante que no está en la orden: <c>(REC, Quarantine)</c>.</summary>
    UnexpectedItem,

    /// <summary>Lo contado <c>Damaged</c>, uno por conteo: <c>(REC, Damaged)</c>.</summary>
    DamagedOnReceipt,

    /// <summary>Informativa: la línea llegó corta al cerrar el documento. Nace resuelta.</summary>
    ShortReceipt,

    /// <summary>«No sé el lote»: una cantidad contada sin lote que el supervisor completa; no mueve stock hasta entonces.</summary>
    LotMissing,

    /// <summary>Un conteo que llegó con la recepción ya confirmada o descartada.</summary>
    LateCount,

    /// <summary>El bin que el servidor sugirió para un almacenamiento dirigido está lleno (spec T4 §5.5). No mueve stock: el sujeto es
    /// el bin lleno y su <c>Count</c> de verificación dice qué hay de verdad.</summary>
    LocationFull,

    /// <summary>En un almacenamiento dirigido, lo que había en el muelle no coincide con lo que la línea esperaba. Se declara con
    /// <c>short</c>: lo encontrado va al bin planeado y el <c>Count</c> del muelle verifica la diferencia (spec T4 §5.5, D-3).</summary>
    QtyMismatch,

    /// <summary>En un picking, el bin no tenía todo lo asignado (spec T6 §5.5.2 y §5.8). Como <c>ShortMove</c>: lo encontrado se toma, la
    /// línea queda <c>Short</c> y un <c>Count</c> ciego verifica el bin.</summary>
    ShortPick,

    /// <summary>En el empaque faltó parte de una línea (spec T7 §5.4 paso 5): lo que falta se suelta en la estación, un <c>Count</c> ciego la
    /// verifica y el pedido se re-asigna.</summary>
    PackShort,

    /// <summary>En el empaque sobró mercancía (spec T7 §5.4 paso 6): sólo la novedad y un <c>Count</c> ciego de la estación.</summary>
    PackOver,

    /// <summary>Al terminar el empaque, el pedido de Quotations ya no es el que se liberó (spec T7 §5.5): bloquea la tarea hasta resolverla.</summary>
    OrderChanged,

    /// <summary>El empacador escaneó un producto distinto del de la línea: llegó equivocado del picking (spec T7 §5.10, D-17). Nombra el <c>Pick</c> y
    /// su línea; el ledger ya se corrigió al reportarla y la cierra su <c>Exchange</c>. Bloquea la tarea hasta resolverla.</summary>
    WrongItemPicked,
}
