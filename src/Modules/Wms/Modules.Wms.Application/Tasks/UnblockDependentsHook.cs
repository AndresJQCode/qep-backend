using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Libera a los dependientes de una tarea que cierra (spec T5 §5.7), dentro de la transacción del cierre y el <b>último</b> gancho del
/// <see cref="TaskClosedNotifier"/>: corre después de los de proceso. Para cada dependiente <c>Blocked</c> mira sus otras dependencias,
/// <b>excluyendo la tarea que cierra</b> (su estado nuevo todavía no está guardado) y las que cerraron antes en la misma transacción (el
/// repositorio las entrega rastreadas, con su estado en memoria): si todas son <c>Done</c>, <c>Unblock</c>. Si la que cierra se canceló, o alguna
/// otra ya estaba cancelada, el dependiente <b>se queda <c>Blocked</c></b>: no se libera lo que esperaba algo que no va a llegar, y el proceso
/// dueño (el pedido, T6 para <c>Pick</c>) decide qué hacer. Quien cierra bloqueó antes la tarea y sus dependientes
/// (<see cref="IWarehouseTaskRepository.LockDependentsAsync"/>), así que dos cierres a la vez no se ven uno al otro como abiertos.
/// </summary>
public sealed class UnblockDependentsHook(IWarehouseTaskRepository tasks) : ITaskClosedHook
{
    public async Task OnClosedAsync(TaskClosed closed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closed);
        var task = closed.Task;
        if (!TaskTypePolicy.CanHaveDependents(task.Type))
        {
            return;
        }

        foreach (var dependent in await tasks.ListBlockedDependentsAsync(task.TenantId, task.Id, cancellationToken))
        {
            if (task.Status == WarehouseTaskStatus.Cancelled)
            {
                dependent.NoteDependencyCancelled(closed.Now);
                continue;
            }

            var others = (await tasks.ListDependenciesAsync(task.TenantId, dependent.Id, cancellationToken))
                .Where(other => other.Id != task.Id)
                .ToList();
            if (others.TrueForAll(other => other.Status == WarehouseTaskStatus.Done))
            {
                dependent.Unblock(closed.Now);
            }
        }
    }
}
