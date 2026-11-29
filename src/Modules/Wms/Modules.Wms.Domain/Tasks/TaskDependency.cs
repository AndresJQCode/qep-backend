namespace Modules.Wms.Domain.Tasks;

/// <summary>Una tarea (<see cref="TaskId"/>) que espera a otra (<see cref="DependsOnTaskId"/>): una fila de <c>wms.task_dependencies</c>
/// (spec T5 §5.7), plana, una tarea puede esperar a N. Sólo se crea con la tarea dependiente y se borra con cualquiera de las dos.</summary>
public sealed class TaskDependency
{
    private TaskDependency()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid TaskId { get; private set; }

    public Guid DependsOnTaskId { get; private set; }

    public static TaskDependency Create(Guid tenantId, Guid taskId, Guid dependsOnTaskId)
    {
        if (taskId == dependsOnTaskId)
        {
            throw new ArgumentException("A task cannot depend on itself.", nameof(dependsOnTaskId));
        }

        return new TaskDependency { TenantId = tenantId, TaskId = taskId, DependsOnTaskId = dependsOnTaskId };
    }
}
