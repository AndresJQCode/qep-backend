namespace Modules.Wms.Domain.Tasks;

/// <summary>Qué pasó en la historia de una tarea (spec 2026-11-26 §6.12). Se persiste por nombre; no se renombra.</summary>
public enum TaskEventKind
{
    Created,
    Published,
    Held,
    Assigned,
    Unassigned,
    Claimed,
    Unclaimed,
    LeaseExpired,
    LeaseResumed,
    PriorityChanged,
    LineConfirmed,
    LineShort,
    LineCancelled,
    Completed,
    Cancelled,

    /// <summary>Pasó a <c>Blocked</c>, o se anotó que una dependencia suya se canceló y sigue ahí (spec T5 §5.7).</summary>
    Blocked,

    /// <summary>Sus dependencias cerraron y volvió al pool.</summary>
    Unblocked,

    /// <summary>Se tomó parte o todo de una línea de un tipo de dos pasos: salió del bin hacia <c>HANDLING</c> (spec T6 §5.5.1).</summary>
    LineTaken,

    /// <summary>El reclamo venció con mercancía en la mano y la tarea pasó a <c>NeedsRecovery</c> (spec T6 §5.3), sin <c>LeaseExpired</c>.</summary>
    NeedsRecovery,

    /// <summary>El empacador abrió una placa en la estación (spec T7 §5.4); <c>detail</c> es su id.</summary>
    HandlingUnitOpened,

    /// <summary>El empacador cerró una placa (<c>Active</c> con saldo, <c>Closed</c> vacía); <c>detail</c> es su id.</summary>
    HandlingUnitClosed,

    /// <summary>Se sacó de una placa <c>Building</c> lo que una línea había metido (el error de dedo, spec T7 §5.4 paso 3); <c>detail</c> es
    /// la placa.</summary>
    LineUnpacked,
}
