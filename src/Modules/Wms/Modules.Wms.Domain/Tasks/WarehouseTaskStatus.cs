namespace Modules.Wms.Domain.Tasks;

/// <summary>Estado de una tarea (spec 2026-11-26 §6.3). Se persiste por nombre; no se renombra.</summary>
public enum WarehouseTaskStatus
{
    Planned,
    Ready,
    Assigned,
    InProgress,
    Done,
    Cancelled,

    /// <summary>Espera a otra tarea (spec T5 §5.7): fuera del pool hasta que sus dependencias cierren. Se cancela, cambia de prioridad o
    /// cancela una línea; nada más.</summary>
    Blocked,

    /// <summary>El reclamo venció con mercancía en la mano (spec T6 §5.3): fuera del pool, conserva el reclamo y su token. Sale porque su
    /// reclamante la retoma (<c>claim</c>, <c>next</c> o una acción tardía con su token) o porque un supervisor la asigna.</summary>
    NeedsRecovery,
}
