namespace Modules.Wms.Domain.Tasks;

/// <summary>Por qué espera una tarea <see cref="WarehouseTaskStatus.Blocked"/> (spec T5 §5.7). Se persiste por nombre; no se renombra.</summary>
public enum TaskBlockedReason
{
    /// <summary>Espera un <c>Replenish</c> que le traiga el stock al bin de picking.</summary>
    WaitingReplenishment,

    /// <summary>Espera que otras tareas de picking terminen (T6).</summary>
    WaitingPicks,
}
