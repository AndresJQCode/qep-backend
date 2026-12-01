using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-11-30 §4.4: los modos de asignación configurados del tenant (<c>wms.task_assignment_modes</c>). Un tipo sin fila vale
/// <see cref="AssignmentModePolicy.Default"/>. La lectura salta filas con un tipo o un modo que este build no conoce (las escribió un pod
/// más nuevo), como <c>KnownTaskValues</c>.
/// </summary>
public interface ITaskAssignmentModeRepository
{
    /// <summary>Sin rastreo: el modo de cada tipo que tiene fila.</summary>
    Task<IReadOnlyDictionary<WarehouseTaskType, TaskAssignmentMode>> FindAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Con rastreo, para cambiarlas: las guarda el <c>SaveChangesAsync</c> del handler.</summary>
    Task<IReadOnlyList<TaskAssignmentModeSetting>> ListForUpdateAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(TaskAssignmentModeSetting setting);
}
