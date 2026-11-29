using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>Una persona acaba de reclamar una tarea de cero en esta transacción (<see cref="WarehouseTask.Claim"/>). Reclamar la que ya
/// tiene en curso (<see cref="WarehouseTask.RenewClaim"/>) no cuenta.</summary>
public sealed record TaskClaimed(WarehouseTask Task, Guid MemberId, DateTimeOffset Now);

/// <summary>Lo que otro proceso hace cuando una tarea se reclama (T4: la sugerencia de destino del almacenamiento dirigido). Corre dentro
/// de la transacción del reclamo, antes de componer la respuesta y de guardar: si falla, no se guarda nada. Análogo a
/// <see cref="ITaskClosedHook"/>.</summary>
public interface ITaskClaimedHook
{
    Task OnClaimedAsync(TaskClaimed claimed, CancellationToken cancellationToken);
}

/// <summary>El único punto por el que pasa un reclamo: lo llaman <c>ClaimTask</c> y <c>NextTask</c>, los dos caminos que pueden reclamar una
/// tarea de cero.</summary>
public sealed class TaskClaimedNotifier(IEnumerable<ITaskClaimedHook> hooks)
{
    public async Task NotifyAsync(TaskClaimed claimed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        foreach (var hook in hooks)
        {
            await hook.OnClaimedAsync(claimed, cancellationToken);
        }
    }
}

/// <summary>Al reclamar una tarea <c>Putaway</c>, calcula y guarda en cada línea abierta las ubicaciones sugeridas. Cada vez que la tarea
/// vuelve al pool y alguien la reclama, se recalcula: la ocupación cambia.</summary>
public sealed class PutawaySuggestionHook(PutawaySuggester suggester) : ITaskClaimedHook
{
    public async Task OnClaimedAsync(TaskClaimed claimed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        if (claimed.Task.Type == WarehouseTaskType.Putaway)
        {
            await suggester.SuggestAsync(claimed.Task, cancellationToken);
        }
    }
}
