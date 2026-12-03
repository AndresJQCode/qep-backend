using Modules.Tenancy.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>Spec 2026-11-26 §6.2: ejecutar una tarea exige el permiso de su proceso.</summary>
public static class TaskTypePermissions
{
    // Un movimiento interno usa el del operario que ya mueve mercancía entre bins; un conteo, el de contar. Un tipo nuevo entra aquí.
    public static string For(WarehouseTaskType type) => type switch
    {
        // T8 §6.5 (D-15): el CrossDock lo hace el operario del muelle.
        WarehouseTaskType.Move or WarehouseTaskType.Putaway or WarehouseTaskType.Replenish or WarehouseTaskType.CrossDock => WmsPermissions.PutawayPerform,
        WarehouseTaskType.Count => WmsPermissions.CountPerform,
        // T7 §5.10 (D-19): la Exchange corrige un pick.
        WarehouseTaskType.Pick or WarehouseTaskType.Exchange => WmsPermissions.PickPerform,
        // T7 §5.4: alistar es parte del empaque (§6.2 del diseño general).
        WarehouseTaskType.Pack or WarehouseTaskType.Stage => WmsPermissions.PackPerform,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Los tipos de tarea que quien llama puede ejecutar.</summary>
    public static IReadOnlyList<WarehouseTaskType> AllowedFor(IExecutionContext executionContext)
    {
        ArgumentNullException.ThrowIfNull(executionContext);
        return [.. Enum.GetValues<WarehouseTaskType>().Where(type => executionContext.HasPermission(For(type)))];
    }
}
