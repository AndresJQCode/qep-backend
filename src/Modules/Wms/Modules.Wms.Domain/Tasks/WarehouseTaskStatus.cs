namespace Modules.Wms.Domain.Tasks;

/// <summary>Estado de una tarea (spec 2026-11-26 §6.3). Se persiste por nombre; no se renombra. <c>NeedsRecovery</c> entra con su corte.</summary>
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
}
