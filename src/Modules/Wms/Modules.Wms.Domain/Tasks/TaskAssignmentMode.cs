namespace Modules.Wms.Domain.Tasks;

/// <summary>
/// Spec 2026-11-30 §4.2 y §5.1 (D-1): cómo se reparten las tareas de un tipo en un tenant. Se persiste por nombre en
/// <c>wms.task_assignment_modes.mode</c> (<c>CK_task_assignment_modes_mode</c>); un valor nuevo es una migración, no un texto nuevo.
/// </summary>
public enum TaskAssignmentMode
{
    /// <summary>El sistema asigna a un operario elegible (el motor llega con R4). «Siguiente tarea» sólo devuelve lo asignado.</summary>
    Automatic,

    /// <summary>Un supervisor asigna. «Siguiente tarea» sólo devuelve lo asignado.</summary>
    Manual,

    /// <summary>Cada operario toma con «Siguiente tarea»: el pool y lo asignado (el comportamiento de antes; el valor por defecto).</summary>
    Free,
}

public static class TaskAssignmentModes
{
    /// <summary>Nombres exactos (sin números ni mayúsculas distintas): la API recibe el nombre y la pantalla lo devuelve.</summary>
    public static bool TryParse(string? text, out TaskAssignmentMode mode)
    {
        mode = TaskAssignmentMode.Free;
        return text is not null
            && Enum.GetNames<TaskAssignmentMode>().Contains(text, StringComparer.Ordinal)
            && Enum.TryParse(text, ignoreCase: false, out mode);
    }
}

/// <summary>Los tipos que «Siguiente tarea» ofrece del pool y los que sólo ofrece si ya están asignados a quien pide.</summary>
public sealed record NextTaskTypes(IReadOnlyList<WarehouseTaskType> Pool, IReadOnlyList<WarehouseTaskType> AssignedOnly);

/// <summary>
/// Spec 2026-11-30 §4.1 y §5.1: el modo de cada tipo. Un tipo sin fila en <c>wms.task_assignment_modes</c> vale <see cref="Default"/>, así
/// que un tipo nuevo aparece solo en la configuración. <b>Un tipo nuevo decide aquí su modo por defecto</b>.
/// </summary>
public static class AssignmentModePolicy
{
    public static TaskAssignmentMode Default(WarehouseTaskType type) => type switch
    {
        WarehouseTaskType.Move or WarehouseTaskType.Count or WarehouseTaskType.Putaway or WarehouseTaskType.Replenish
            or WarehouseTaskType.Pick or WarehouseTaskType.Pack or WarehouseTaskType.Stage
            or WarehouseTaskType.Exchange or WarehouseTaskType.CrossDock => TaskAssignmentMode.Free,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Si las tareas de ese tipo se toman del pool con «Siguiente tarea»: sólo en <see cref="TaskAssignmentMode.Free"/> (o sin
    /// fila, que vale <see cref="Default"/>). Lo usa también el push de la urgente libre (revisión I-2 de R2): avisar de una tarea que nadie
    /// puede pedir mandaría a los operarios a un 204.</summary>
    public static bool IsTakenFromThePool(WarehouseTaskType type, TaskAssignmentMode? configured) =>
        (configured ?? Default(type)) == TaskAssignmentMode.Free;

    /// <summary>Todos los tipos, en el orden del enum, con su fila o su valor por defecto: la lectura de ajustes los trae siempre todos.</summary>
    public static IReadOnlyList<KeyValuePair<WarehouseTaskType, TaskAssignmentMode>> Resolve(
        IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode> configured)
    {
        ArgumentNullException.ThrowIfNull(configured);
        return
        [
            .. Enum.GetValues<WarehouseTaskType>()
                .Select(type => KeyValuePair.Create(type, configured.TryGetValue(type, out var mode) ? mode : Default(type))),
        ];
    }

    /// <summary>
    /// Spec §5.1 y §7.6: de los tipos que quien pide puede hacer, los <see cref="TaskAssignmentMode.Free"/> se ofrecen del pool y los
    /// <see cref="TaskAssignmentMode.Manual"/> y <see cref="TaskAssignmentMode.Automatic"/> sólo si ya están asignados a él (en
    /// <c>Automatic</c>, por la oferta del motor de R4 o por un supervisor).
    /// </summary>
    public static NextTaskTypes SplitForNext(
        IReadOnlyCollection<WarehouseTaskType> allowed, IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode> configured)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        ArgumentNullException.ThrowIfNull(configured);

        var pool = new List<WarehouseTaskType>();
        var assignedOnly = new List<WarehouseTaskType>();
        foreach (var type in allowed)
        {
            var mode = configured.TryGetValue(type, out var found) ? found : Default(type);
            (mode == TaskAssignmentMode.Free ? pool : assignedOnly).Add(type);
        }

        return new NextTaskTypes(pool, assignedOnly);
    }
}

/// <summary>
/// Spec 2026-11-30 §4.4: una fila de <c>wms.task_assignment_modes</c> (PK <c>tenant_id, task_type</c>), sólo para los tipos que alguna vez se
/// configuraron. Vive en el área de tareas y no como colección de <c>WmsSettings</c> (que es de <c>Inbound</c> y no puede conocer los tipos
/// de tarea, <c>DomainAreasOnlyDependDownwards</c>); la versión que la protege es la de la fila de ajustes, que el handler sube.
/// </summary>
public sealed class TaskAssignmentModeSetting
{
    private TaskAssignmentModeSetting()
    {
    }

    public Guid TenantId { get; private set; }

    public WarehouseTaskType TaskType { get; private set; }

    public TaskAssignmentMode Mode { get; private set; }

    public static TaskAssignmentModeSetting Create(Guid tenantId, WarehouseTaskType type, TaskAssignmentMode mode) =>
        new() { TenantId = tenantId, TaskType = type, Mode = mode };

    /// <summary><c>false</c> y nada cambia si ya tenía ese modo.</summary>
    public bool Set(TaskAssignmentMode mode)
    {
        if (Mode == mode)
        {
            return false;
        }

        Mode = mode;
        return true;
    }
}
