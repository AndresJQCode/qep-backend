using Microsoft.Extensions.Logging;
using Modules.Tenancy.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.Infrastructure.Workers;

/// <summary>El plan de una bodega y cuándo volver a mirarla aunque nadie la pida (<c>null</c>: sólo si alguien la pide).</summary>
internal sealed record AssignmentPass(IReadOnlyList<AssignmentOffer> Offers, DateTimeOffset? RetryAt)
{
    public static readonly AssignmentPass Nothing = new([], null);
}

/// <summary>
/// Spec 2026-11-30 §5.4 (R4): los pasos del motor de asignación automática, sin hosting. Cada método es una transacción propia y se llama en
/// un scope nuevo (<see cref="WmsAssignmentWorker"/>): nada queda rastreado de un paso al otro. El orden de candados es el de <c>wms.md</c>:
/// el del operario (<see cref="TaskMemberLocks"/>) y después la fila de la tarea; por eso las lecturas que arman el plan no bloquean nada y
/// cada par se revalida bajo los dos candados. Guarda por <see cref="IWmsUnitOfWork"/>: la oferta es una transición a <c>Assigned</c>, así que
/// el aviso en vivo, la campana y el push salen solos, y retirar una oferta despierta otra vez la bodega.
/// </summary>
internal sealed partial class AutoAssignmentEngine(
    AutoAssignmentStore store,
    IWarehouseTaskRepository tasks,
    IWmsUnitOfWork unitOfWork,
    IWmsMemberDirectory members,
    IWmsOperatorReachability reachability,
    ILogger<AutoAssignmentEngine> logger)
{
    public const int WakeupBatchSize = 20;

    public const int ExpiryBatchSize = 100;

    /// <summary>Tope de tareas que una pasada mira por bodega: más que operarios libres no sirve.</summary>
    public const int TaskWindow = 200;

    /// <summary>Cuánto espera una bodega cuyo plan no se pudo aplicar entero antes de volver a mirarse.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms assignment engine could not ask who is reachable in tenant {TenantId}; nobody gets an offer this pass.")]
    private static partial void LogReachabilityFailed(ILogger logger, Guid tenantId, Exception exception);

    public async Task<IReadOnlyList<ClaimedWakeup>> ClaimWakeupsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var claimed = await store.ClaimWakeupsAsync(now, WakeupBatchSize, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return claimed;
    }

    public Task<IReadOnlyList<PendingOffer>> ListExpiredOffersAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        store.ListExpiredOffersAsync(now, ExpiryBatchSize, cancellationToken);

    /// <summary>
    /// Retira la oferta bajo el candado del operario y el de la tarea. Con <paramref name="expired"/> pide que esté vencida; sin él la retira
    /// si su operario ya no está disponible con señal en la bodega. Si ya no hay oferta (la reclamaron o la reasignaron) no se toca. Devuelve
    /// si la retiró.
    /// </summary>
    public async Task<bool> WithdrawAsync(PendingOffer offer, DateTimeOffset now, bool expired, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(TaskMemberLocks.For(offer.MemberId), cancellationToken);
        if (!await tasks.LockAsync(offer.TenantId, offer.TaskId, cancellationToken)
            || await tasks.GetAsync(offer.TenantId, offer.TaskId, cancellationToken) is not { } task
            || task.AssignedMemberId != offer.MemberId
            || task.OfferExpiresAt is not { } expiresAt)
        {
            return false;
        }

        if (expired && expiresAt >= now)
        {
            return false;
        }

        // Para soltarla se mira sólo la fila del estado (disponible ahí y con señal): «elegible» exige además no tener oferta pendiente, y la
        // propia oferta lo excluiría siempre.
        if (!expired && await StillAvailableAsync(offer, task.WarehouseId.Value, cancellationToken))
        {
            return false;
        }

        task.WithdrawOffer(now, expired ? AutoAssignmentPolicy.OfferExpired : AutoAssignmentPolicy.OfferReleased);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Las ofertas de la bodega cuyo operario ya no es elegible ahí (sin candados; cada una se revalida al retirarla).</summary>
    public Task<IReadOnlyList<PendingOffer>> ListOffersToReleaseAsync(ClaimedWakeup wakeup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wakeup);
        return store.ListOffersToReleaseAsync(wakeup.TenantId, wakeup.WarehouseId, cancellationToken);
    }

    /// <summary>
    /// Spec §5.2 y §5.3: el plan de la bodega, leído sin candados. Vacío si el tenant no tiene tipos en <c>Automatic</c>, si no hay tareas
    /// libres de esos tipos o si nadie elegible es alcanzable. Revisión I-1: <see cref="AssignmentPass.RetryAt"/> dice cuándo volver a mirar
    /// aunque nadie escriba el despertador: el fin del primer enfriamiento que dejó una tarea sin oferta, o <see cref="RetryDelay"/> si falló
    /// la pregunta de alcanzabilidad.
    /// </summary>
    public async Task<AssignmentPass> PlanAsync(ClaimedWakeup wakeup, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wakeup);
        var automatic = await store.AutomaticTypesAsync(wakeup.TenantId, cancellationToken);
        if (automatic.Count == 0)
        {
            return AssignmentPass.Nothing;
        }

        var free = await store.ListFreeTasksAsync(wakeup.TenantId, wakeup.WarehouseId, automatic, TaskWindow, cancellationToken);
        if (free.Count == 0)
        {
            return AssignmentPass.Nothing;
        }

        var operators = await store.ListEligibleOperatorsAsync(wakeup.TenantId, wakeup.WarehouseId, null, cancellationToken);
        if (operators.Count == 0)
        {
            return AssignmentPass.Nothing;
        }

        // Spec §5.2.3: el permiso del tipo y el de leer documentos, por membresías activas.
        var readers = (await members.ListWithPermissionAsync(wakeup.TenantId, WmsPermissions.DocumentRead, cancellationToken)).ToHashSet();
        var byType = new Dictionary<WarehouseTaskType, HashSet<Guid>>();
        foreach (var type in free.Select(task => task.Type).Distinct())
        {
            byType[type] = [.. (await members.ListWithPermissionAsync(wakeup.TenantId, TaskTypePermissions.For(type), cancellationToken))
                .Where(readers.Contains)];
        }

        // Spec §5.2.4: alcanzable (hub o push). Una falla al preguntar no ofrece nada en esta pasada (ofrecer a un celular mudo deja la tarea
        // quieta tres minutos) y la bodega se vuelve a mirar en RetryDelay: el despertador no se borra.
        IReadOnlySet<Guid> reachable;
        try
        {
            reachable = await reachability.FindReachableAsync(
                wakeup.TenantId, [.. operators.Select(item => item.MemberId)], cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogReachabilityFailed(logger, wakeup.TenantId, exception);
            return new AssignmentPass([], now + RetryDelay);
        }

        var candidates = operators.Where(item => reachable.Contains(item.MemberId)).ToList();
        var exclusions = await store.ListExclusionsAsync(
            wakeup.TenantId, [.. free.Select(task => task.TaskId)], now, cancellationToken);
        bool CanDo(Guid member, WarehouseTaskType type) => byType.TryGetValue(type, out var allowed) && allowed.Contains(member);
        var offers = AutoAssignmentPlanner.Plan(free, candidates, CanDo, (task, member) => exclusions.ContainsKey((task, member)), now);
        return new AssignmentPass(offers, AutoAssignmentPlanner.RetryAt(free, candidates, offers, CanDo, exclusions));
    }

    /// <summary>
    /// Aplica un par del plan: candado del operario → candado de la tarea → revalida (la tarea sigue <c>Ready</c>, sin asignado y de un tipo en
    /// <c>Automatic</c>; el operario sigue elegible en la bodega) → <see cref="WarehouseTask.OfferTo"/>. Devuelve <c>false</c> si algo cambió
    /// en el medio; la bodega se vuelve a mirar.
    /// </summary>
    public async Task<bool> OfferAsync(ClaimedWakeup wakeup, AssignmentOffer offer, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wakeup);
        ArgumentNullException.ThrowIfNull(offer);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(TaskMemberLocks.For(offer.MemberId), cancellationToken);
        if (!await tasks.LockAsync(wakeup.TenantId, offer.TaskId, cancellationToken)
            || await tasks.GetAsync(wakeup.TenantId, offer.TaskId, cancellationToken) is not { } task
            || task.Status != WarehouseTaskStatus.Ready
            || task.AssignedMemberId is not null
            || task.WarehouseId.Value != wakeup.WarehouseId
            || !(await store.AutomaticTypesAsync(wakeup.TenantId, cancellationToken)).Contains(task.Type)
            || (await store.ListEligibleOperatorsAsync(wakeup.TenantId, wakeup.WarehouseId, offer.MemberId, cancellationToken)).Count == 0)
        {
            return false;
        }

        task.OfferTo(offer.MemberId, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Revisión I-1: la reconciliación (<see cref="AutoAssignmentStore.ReconcileAsync"/>), en su propia transacción.</summary>
    public async Task<int> ReconcileAsync(DateTimeOffset now, DateTimeOffset lookAt, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var asked = await store.ReconcileAsync(now, lookAt, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return asked;
    }

    public async Task FinishAsync(ClaimedWakeup wakeup, DateTimeOffset? retryAt, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await store.FinishAsync(wakeup, retryAt, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Cuánto falta para volver a mirar (cero si ya); <c>null</c> si no hay ofertas pendientes ni bodegas pedidas.</summary>
    public async Task<TimeSpan?> NextDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = await store.NextDueAsync(now, cancellationToken);
        return due is { } next ? (next > now ? next - now : TimeSpan.Zero) : null;
    }

    private async Task<bool> StillAvailableAsync(PendingOffer offer, Guid warehouseId, CancellationToken cancellationToken) =>
        (await store.ListOffersToReleaseAsync(offer.TenantId, warehouseId, cancellationToken)).All(item => item.TaskId != offer.TaskId);
}
