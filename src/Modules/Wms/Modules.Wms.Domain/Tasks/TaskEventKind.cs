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
}
