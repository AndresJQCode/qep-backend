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
}
