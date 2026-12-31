using BuildingBlocks.Application;
using BuildingBlocks.Application.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Realtime;
using Npgsql;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-11-28 §4.1: además de guardar, es el <b>único punto</b> por donde sale todo cambio de una tarea que el operario o el
/// supervisor deben ver. Compara, por tarea, la instantánea de la primera vez que la unidad la vio con el estado final al commit
/// (<see cref="WmsTaskNoticePlanner"/>) y publica en vivo <b>después</b> del commit: <c>wmsTaskChanged</c> al miembro afectado y
/// <c>wmsWarehouseTasksChanged</c> a la bodega, por el coalescedor. Si la transacción se deshace o se dispone sin guardar, lo pendiente
/// se descarta. Publicar nunca rompe la escritura: cada publicación va en su <c>try</c> y deja log sólo con ids.
/// <para>Spec §4.4: la campana va por el outbox, <b>en la misma transacción</b>: antes de guardar escribe un <c>wms.task.notice.v1</c> por
/// miembro (<see cref="IWmsEventPublisher.PublishTaskNotice"/>) con el id del hecho de la historia que lo causó.</para>
/// </summary>
internal sealed partial class WmsUnitOfWork(
    WmsDbContext dbContext,
    ILogger<WmsUnitOfWork> logger,
    IRealtimeMemberPublisher memberPublisher,
    WmsWarehouseNoticeCoalescer warehouseNotices,
    IWmsEventPublisher events,
    IBalanceChangeQueue balanceChanges,
    WmsStockMovedBuffer stockMoved,
    IClock clock,
    IWmsMemberDirectory members,
    IRealtimePublisher topicPublisher) : IWmsUnitOfWork
{
    /// <summary>Spec 2026-11-28 §4.7: most operators one free urgent task can reach. Past it the push stops and a warning says so: a tenant
    /// with thousands of members must not turn one priority change into thousands of outbox rows in the supervisor's request.</summary>
    internal const int MaxUrgentFreeRecipients = 200;

    /// <summary>Spec 2026-12-07 §2.1 regla 6: most <c>wmsStockMoved</c> routes one commit notices per warehouse. Past it they stop and a
    /// warning says so: a receipt or an adjustment of hundreds of lines must not flood the topic, and the viewer rereads the bins anyway.</summary>
    internal const int MaxStockMovedPerCommit = 100;

    private static readonly TaskAssignmentMode[] KnownAssignmentModes = Enum.GetValues<TaskAssignmentMode>();

    private readonly WmsTaskNoticeBuffer _taskNotices = new();

    /// <summary>Si la unidad guarda algo visto sin commitear; las pruebas comprueban que se vacía al deshacer y al fallar.</summary>
    internal bool HasPendingTaskNotices => !_taskNotices.IsEmpty;

    /// <summary>Si el ledger anotó movimientos que todavía no se avisaron; las pruebas comprueban que se vacía al deshacer y al fallar.</summary>
    internal bool HasPendingStockMoved => !stockMoved.IsEmpty;

    /// <summary>Primera clave del lock de dos claves de Bodegas (ver <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>). La
    /// numeración de ajustes la comparte con su propio lock bloqueante.</summary>
    internal const int WmsLockNamespace = BuildingBlocks.Application.AdvisoryLockNamespaces.Wms;

    private const string BeforeSavingSavepoint = "wms_before_saving";

    [LoggerMessage(Level = LogLevel.Error, Message = "ledger mutation attempted")]
    private static partial void LogLedgerMutationAttempted(ILogger logger, Exception exception);

    public async Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        // Una transacción nueva es una unidad nueva: lo que la anterior vio sin commitear (disposed sin guardar) no sale.
        _taskNotices.Clear();
        balanceChanges.ClearStaged();
        stockMoved.Clear();
        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        return new NoticeScopedTransaction(transaction, _taskNotices, balanceChanges, stockMoved);
    }

    /// <summary>Al disponer la transacción (commiteada o deshecha) lo que la unidad vio sin commitear se descarta: un rollback no deja
    /// avisos esperando al próximo commit del mismo scope.</summary>
    private sealed class NoticeScopedTransaction(
        IDbContextTransaction inner, WmsTaskNoticeBuffer notices, IBalanceChangeQueue balanceChanges, WmsStockMovedBuffer stockMoved)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await inner.DisposeAsync();
            }
            finally
            {
                notices.Clear();
                balanceChanges.ClearStaged();
                stockMoved.Clear();
            }
        }
    }

    // Precedente: AutomationsUnitOfWork. La forma de dos claves es un espacio aparte del de una sola clave, y sin transacción abierta
    // el lock no serializaría nada: se libera con ella.
    public async Task<bool> TryLockDocumentAsync(Guid documentId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("TryLockDocumentAsync requires the transaction from BeginTransactionAsync.");
        }

        var taken = await dbContext.Database.SqlQuery<bool>(
            $"SELECT pg_try_advisory_xact_lock({WmsLockNamespace}, hashtext({documentId.ToString()})) AS \"Value\"")
            .ToListAsync(cancellationToken);
        return taken.Single();
    }

    // La misma clave de dos claves que TryLockDocumentAsync: quien espera aquí queda detrás de confirmar, cerrar o descartar el documento.
    public async Task LockDocumentAsync(Guid documentId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockDocumentAsync requires the transaction from BeginTransactionAsync.");
        }

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({WmsLockNamespace}, hashtext({documentId.ToString()}))", cancellationToken);
    }

    public async Task LockAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockAsync requires the transaction from BeginTransactionAsync.");
        }

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({WmsLockNamespace}, hashtext({key}))", cancellationToken);
    }

    // La subconsulta fija el orden y la función va afuera: así los candados se toman en el orden recibido.
    public async Task LockAllAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        if (EnsureLockable(keys, nameof(LockAllAsync)) is { } all)
        {
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"""
                SELECT pg_advisory_xact_lock({WmsLockNamespace}, hashtext(k.key))
                FROM (SELECT u.key FROM unnest({all}) WITH ORDINALITY AS u(key, position) ORDER BY u.position) AS k
                """,
                cancellationToken);
        }
    }

    public async Task LockAllSharedAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        if (EnsureLockable(keys, nameof(LockAllSharedAsync)) is { } all)
        {
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"""
                SELECT pg_advisory_xact_lock_shared({WmsLockNamespace}, hashtext(k.key))
                FROM (SELECT u.key FROM unnest({all}) WITH ORDINALITY AS u(key, position) ORDER BY u.position) AS k
                """,
                cancellationToken);
        }
    }

    // Las claves a tomar; null si no hay ninguna.
    private string[]? EnsureLockable(IReadOnlyList<string> keys, string operation)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException($"{operation} requires the transaction from BeginTransactionAsync.");
        }

        return keys.Count == 0 ? null : [.. keys];
    }

    public void DiscardPendingChanges()
    {
        dbContext.ChangeTracker.Clear();
        _taskNotices.Clear();
        balanceChanges.ClearStaged();
        stockMoved.Clear();
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        // Antes de guardar: lo que el cambio dejó en la historia sólo se ve mientras es Added, y la instantánea de «antes» sólo mientras EF
        // conserva los valores originales.
        ObserveTasks();
        ObserveAvailability();
        var plan = _taskNotices.Plan(FinalSnapshotsOf());
        var availabilityPlan = _taskNotices.PlanAvailability(FinalAvailabilityOf());
        // Spec 2026-11-30 §5.4 (R4): el despertador del motor, planeado con las mismas instantáneas y escrito dentro de la transacción.
        var wakeups = _taskNotices.PlanWakeups(FinalSnapshotsOf(), FinalAvailabilityOf());
        var tenantsTurnedAutomatic = TenantsTurnedAutomatic();

        // La campana (spec §4.4) sí es parte de la transacción: un mensaje de outbox por miembro, atómico con el cambio. Si no se puede
        // escribir, la acción falla (como el resto del outbox de Wms).
        WriteBellNotices(plan);

        // Spec §4.7: el push sin campana de la tarea urgente que nadie tiene, sólo si el ajuste del tenant lo pide. Con el valor por defecto
        // (Off) el costo es una lectura del ajuste, y sólo cuando una tarea libre pasa a urgente.
        await WriteUrgentFreeNoticesAsync(plan, cancellationToken);

        int written;
        try
        {
            written = await PersistAsync(cancellationToken);
            await WriteWakeupsSafelyAsync(wakeups, tenantsTurnedAutomatic, cancellationToken);

            // Lo último que toma la transacción: lo que el ledger y las reservas anotaron, en un solo INSERT ordenado (spec T5 §6.6).
            await balanceChanges.EnqueueStagedAsync(cancellationToken);
            if (dbContext.Database.CurrentTransaction is { } transaction)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch
        {
            // Un guardado que falla no deja los avisos rastreados: quien reintente en este mismo contexto no los escribiría dos veces.
            DiscardUnsavedBellNotices();
            balanceChanges.ClearStaged();
            stockMoved.Clear();
            // Las instantáneas viejas no sirven a un reintento del mismo scope: lo que se relea parte de otro «antes».
            _taskNotices.Clear();
            throw;
        }

        // Después del commit: quien relee por HTTP ya ve el cambio. La unidad queda en blanco para lo que venga.
        _taskNotices.Clear();
        var stockMovedPlan = WmsStockMovedPlanner.Plan(stockMoved.Drain(), MaxStockMovedPerCommit);
        await PublishLiveAsync(plan);
        await PublishStockMovedAsync(stockMovedPlan);
        await PublishAvailabilityAsync(availabilityPlan, plan.OperatorBoards, plan.OperatorWorkers);
        return written;
    }

    // Spec 2026-11-30 §5.4: un tipo que pasa a Automatic despierta todas las bodegas activas del tenant. Se lee antes de guardar: después las
    // filas quedan Unchanged.
    private HashSet<Guid> TenantsTurnedAutomatic() =>
    [
        .. dbContext.ChangeTracker.Entries<TaskAssignmentModeSetting>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified && entry.Entity.Mode == TaskAssignmentMode.Automatic)
            .Select(entry => entry.Entity.TenantId),
    ];

    /// <summary>
    /// Spec 2026-11-30 §5.4 (R4): el upsert del despertador por bodega, después de guardar y antes del commit (atómico con el cambio). Sólo
    /// si el tenant tiene algún tipo en <c>Automatic</c>, y una tarea libre sólo si su tipo lo está: con todo en <c>Free</c> (el default) el
    /// costo es una lectura de los modos y sólo cuando algo pudo crear un par tarea–operario. El <c>INSERT</c> timbra la cola
    /// <c>wms_assignment</c> tras el commit (<c>QueueDoorbellInterceptor</c>).
    /// </summary>
    private async Task WriteWakeupsAsync(
        IReadOnlyList<AssignmentWakeup> wakeups, HashSet<Guid> tenantsTurnedAutomatic, CancellationToken cancellationToken)
    {
        if (wakeups.Count == 0 && tenantsTurnedAutomatic.Count == 0)
        {
            return;
        }

        var targets = new HashSet<(Guid TenantId, Guid WarehouseId)>();
        var knownTypes = KnownTaskValues.Types;
        foreach (var tenant in wakeups.Select(wakeup => wakeup.TenantId).Concat(tenantsTurnedAutomatic).Distinct())
        {
            var automatic = (await dbContext.Set<TaskAssignmentModeSetting>().AsNoTracking()
                    .Where(row => row.TenantId == tenant && row.Mode == TaskAssignmentMode.Automatic && knownTypes.Contains(row.TaskType))
                    .Select(row => row.TaskType)
                    .ToListAsync(cancellationToken))
                .ToHashSet();
            if (automatic.Count == 0)
            {
                continue;
            }

            foreach (var wakeup in wakeups.Where(item => item.TenantId == tenant))
            {
                if (wakeup.Type is not { } type || automatic.Contains(type))
                {
                    targets.Add((tenant, wakeup.WarehouseId));
                }
            }

            if (tenantsTurnedAutomatic.Contains(tenant))
            {
                var tenantId = tenant;
                var active = await dbContext.Warehouses.AsNoTracking()
                    .Where(warehouse => warehouse.TenantId == tenantId && warehouse.IsActive)
                    .Select(warehouse => warehouse.Id)
                    .ToListAsync(cancellationToken);
                targets.UnionWith(active.Select(id => (tenant, id.Value)));
            }
        }

        var now = clock.UtcNow;
        // Revisión M-1: en orden de clave, para que dos transacciones que piden las mismas bodegas no se traben en orden inverso.
        foreach (var (tenantId, warehouseId) in targets.OrderBy(target => target.TenantId).ThenBy(target => target.WarehouseId))
        {
            await AssignmentWakeupModel.UpsertAsync(dbContext, tenantId, warehouseId, now, cancellationToken);
        }
    }

    // Sin transacción explícita el cambio ya se confirmó en el SaveChanges de EF: si el despertador falla no se lanza (un reintento del
    // llamador duplicaría el cambio); queda el log y la reconciliación del motor (WmsAssignmentWorker, revisión I-1) pide la bodega en su
    // próxima pasada. Con transacción, falla todo junto.
    private async Task WriteWakeupsSafelyAsync(
        IReadOnlyList<AssignmentWakeup> wakeups, HashSet<Guid> tenantsTurnedAutomatic, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await WriteWakeupsAsync(wakeups, tenantsTurnedAutomatic, cancellationToken);
            return;
        }

        try
        {
            await WriteWakeupsAsync(wakeups, tenantsTurnedAutomatic, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogWakeupFailed(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms could not wake the assignment engine after a change saved without a transaction.")]
    private static partial void LogWakeupFailed(ILogger logger, Exception exception);

    // Revisión M-2: la bodega del turno de los operarios cuya «tarea en curso» cambió, leída después del commit y fuera de la transacción.
    // Una falla al leer no rompe nada: se publica igual a la bodega de la tarea y se deja el log.
    private async Task<IReadOnlyList<WarehouseTouch>> ShiftBoardsOfAsync(IReadOnlySet<MemberTouch> workers)
    {
        if (workers.Count == 0)
        {
            return [];
        }

        var found = new List<WarehouseTouch>();
        foreach (var tenant in workers.GroupBy(worker => worker.TenantId))
        {
            var ids = tenant.Select(worker => worker.MemberId).ToArray();
            try
            {
                var warehouses = await dbContext.Set<OperatorAvailability>().AsNoTracking()
                    .Where(row => row.TenantId == tenant.Key && ids.Contains(row.MemberId) && row.WarehouseId != null)
                    .Select(row => row.WarehouseId!.Value)
                    .ToListAsync(CancellationToken.None);
                found.AddRange(warehouses.Select(warehouse => new WarehouseTouch(tenant.Key, warehouse)));
            }
            catch (Exception exception)
            {
                WmsRealtimeLog.ShiftBoardsUnresolved(logger, tenant.Key, exception);
            }
        }

        return found;
    }

    // Spec 2026-11-30 §7.4: la fila de disponibilidad, como las tareas: la instantánea de «antes» sólo existe mientras EF conserva los
    // valores originales, así que se toma la primera vez que la unidad la ve.
    private void ObserveAvailability()
    {
        foreach (var entry in dbContext.ChangeTracker.Entries<OperatorAvailability>())
        {
            if (entry.State is EntityState.Detached or EntityState.Deleted or EntityState.Unchanged)
            {
                continue;
            }

            _taskNotices.ObserveAvailability(
                (entry.Entity.TenantId, entry.Entity.MemberId),
                () => entry.State == EntityState.Added
                    ? null
                    : new AvailabilitySnapshot(
                        entry.Entity.TenantId,
                        entry.Entity.MemberId,
                        entry.Property(row => row.WarehouseId).OriginalValue,
                        entry.Property(row => row.Version).OriginalValue,
                        entry.Property(row => row.SignalLostAt).OriginalValue is not null,
                        entry.Property(row => row.State).OriginalValue == OperatorAvailabilityState.Available));
        }
    }

    private Func<(Guid TenantId, Guid MemberId), AvailabilitySnapshot?> FinalAvailabilityOf()
    {
        var finals = dbContext.ChangeTracker.Entries<OperatorAvailability>()
            .Where(entry => entry.State is not (EntityState.Detached or EntityState.Deleted))
            .ToDictionary(
                entry => (entry.Entity.TenantId, entry.Entity.MemberId),
                entry => new AvailabilitySnapshot(
                    entry.Entity.TenantId, entry.Entity.MemberId, entry.Entity.WarehouseId, entry.Entity.Version, entry.Entity.SignalLostAt is not null,
                    entry.Entity.State == OperatorAvailabilityState.Available));
        return key => finals.GetValueOrDefault(key);
    }

    // Después del commit y sin romper la escritura, como las tareas: un try por publicación y log sólo con ids. El tablero va uno por bodega
    // y por commit (spec §7.4), sin pasar por el coalescedor del tópico de la bodega.
    // Spec 2026-12-07 §2.1: directo por el publicador del hub y sin el coalescedor: cada aviso lleva ids distintos y fundirlos perdería las
    // rutas. Va después del commit, un try por aviso, y el log sólo lleva ids.
    private async Task PublishStockMovedAsync(StockMovedPlan plan)
    {
        foreach (var capped in plan.Capped)
        {
            WmsRealtimeLog.StockMovedCapped(logger, capped.TenantId, capped.WarehouseId, capped.Total, MaxStockMovedPerCommit);
        }

        foreach (var notice in plan.Notices)
        {
            try
            {
                // reason por nombre: con JsonSerializerDefaults.Web un enum sin ToString() saldría como número.
                await topicPublisher.PublishAsync(
                    notice.TenantId, WmsRealtimeTopics.WarehouseOf(notice.WarehouseId), WmsRealtimeEvents.StockMoved,
                    new
                    {
                        movementId = notice.MovementId,
                        reason = notice.Reason.ToString(),
                        fromLocationId = notice.FromLocationId,
                        toLocationId = notice.ToLocationId,
                        handlingUnitCode = notice.HandlingUnitCode,
                        occurredAt = notice.OccurredAt,
                    },
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                WmsRealtimeLog.StockMovedNoticeFailed(logger, notice.TenantId, notice.WarehouseId, notice.MovementId, exception);
            }
        }
    }

    private async Task PublishAvailabilityAsync(
        AvailabilityNoticePlan plan, IReadOnlySet<WarehouseTouch> taskBoards, IReadOnlySet<MemberTouch> workers)
    {
        foreach (var notice in plan.Members)
        {
            try
            {
                await memberPublisher.PublishToMemberAsync(
                    notice.TenantId, notice.MemberId, WmsRealtimeEvents.AvailabilityChanged, new { version = notice.Version }, CancellationToken.None);
            }
            catch (Exception exception)
            {
                WmsRealtimeLog.AvailabilityNoticeFailed(logger, notice.TenantId, notice.MemberId, exception);
            }
        }

        var shiftBoards = await ShiftBoardsOfAsync(workers);
        foreach (var board in WmsAvailabilityNoticePlanner.OperatorBoards(plan.Boards, taskBoards, shiftBoards))
        {
            try
            {
                await topicPublisher.PublishAsync(
                    board.TenantId, WmsRealtimeTopics.OperatorsOf(board.WarehouseId), WmsRealtimeEvents.OperatorsChanged,
                    new { warehouseId = board.WarehouseId }, CancellationToken.None);
            }
            catch (Exception exception)
            {
                WmsRealtimeLog.OperatorsBoardNoticeFailed(logger, board.TenantId, board.WarehouseId, exception);
            }
        }
    }

    public Task FlushAsync(CancellationToken cancellationToken) => PersistAsync(cancellationToken);

    private void WriteBellNotices(TaskNoticePlan plan)
    {
        if (plan.Bell.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        foreach (var notice in plan.Bell)
        {
            events.PublishTaskNotice(
                notice.TenantId, notice.MemberId, notice.TaskId, notice.Number, notice.WarehouseId, notice.Kind, notice.EventId, now);
        }
    }

    private async Task WriteUrgentFreeNoticesAsync(TaskNoticePlan plan, CancellationToken cancellationToken)
    {
        if (plan.UrgentFree.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        foreach (var notice in plan.UrgentFree)
        {
            var mode = await dbContext.Set<WmsSettings>().AsNoTracking()
                .Where(settings => settings.TenantId == notice.TenantId)
                .Select(settings => (UrgentFreeTaskPushMode?)settings.UrgentFreeTaskPush)
                .SingleOrDefaultAsync(cancellationToken);
            if (mode != UrgentFreeTaskPushMode.WarehouseOperators)
            {
                continue;
            }

            // D-12 del spec 2026-11-30 (resuelta por el owner el 2026-12-01): el aviso va a quien puede actuar. En Free, los operarios del
            // tipo; en Manual, los supervisores (wms.task.manage), porque «Siguiente tarea» ya no les ofrece la tarea a los operarios; en
            // Automatic, nadie: el motor (R4) se la ofrece a un operario y esa oferta ya es el aviso. Mismo evento, misma idempotencia: el
            // consumidor sólo lee el memberId de cada mensaje.
            var knownModes = KnownAssignmentModes;
            var typeMode = await dbContext.Set<TaskAssignmentModeSetting>().AsNoTracking()
                .Where(row => row.TenantId == notice.TenantId && row.TaskType == notice.Type && knownModes.Contains(row.Mode))
                .Select(row => (TaskAssignmentMode?)row.Mode)
                .SingleOrDefaultAsync(cancellationToken);
            if (UrgentFreeAudience.PermissionFor(notice.Type, typeMode) is not { } audience)
            {
                continue;
            }

            // «Quien puede actuar»: las membresías activas con ese permiso y con ver documentos (no hay asignación de miembros a bodegas:
            // member_scopes está vacía y nadie la lee), sin quien hizo el cambio. Es Tenancy, otra base y otro contexto: si falla, el push no
            // sale y la acción del supervisor sigue.
            IReadOnlyList<Guid> operators;
            try
            {
                var performers = await members.ListWithPermissionAsync(notice.TenantId, audience, cancellationToken);
                var readers = await members.ListWithPermissionAsync(notice.TenantId, WmsPermissions.DocumentRead, cancellationToken);
                var readable = readers.ToHashSet();
                operators = [.. performers.Where(readable.Contains).Where(member => member != notice.ActorMemberId).Distinct().Order()];
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                WmsRealtimeLog.UrgentFreeRecipientsFailed(logger, notice.TenantId, notice.TaskId, exception);
                continue;
            }

            if (operators.Count > MaxUrgentFreeRecipients)
            {
                WmsRealtimeLog.UrgentFreeRecipientsCapped(logger, notice.TenantId, notice.TaskId, operators.Count, MaxUrgentFreeRecipients);
                operators = [.. operators.Take(MaxUrgentFreeRecipients)];
            }

            foreach (var member in operators)
            {
                events.PublishTaskUrgentFree(notice.TenantId, member, notice.TaskId, notice.WarehouseId, notice.EventId, now);
            }
        }
    }

    private void DiscardUnsavedBellNotices()
    {
        foreach (var entry in dbContext.ChangeTracker.Entries<WmsOutboxMessage>()
                     .Where(entry => entry.State == EntityState.Added
                         && entry.Entity.EventName is WmsEventPublisher.TaskNoticeEvent or WmsEventPublisher.TaskUrgentFreeEvent)
                     .ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    // Guarda sin commitear (CreateMoveTask, ReportIncident llaman FlushAsync): tras este SaveChanges EF reinicia los valores originales,
    // así que lo que la unidad ve en cada guardado se anota antes y la instantánea inicial sobrevive hasta el commit.
    private void ObserveTasks()
    {
        var newEvents = dbContext.ChangeTracker.Entries<WarehouseTaskEvent>()
            .Where(entry => entry.State == EntityState.Added)
            .GroupBy(entry => entry.Entity.TaskId)
            .ToDictionary(group => group.Key, group => group.Select(entry => new TaskEventFact(entry.Entity.Id, entry.Entity.Kind, entry.Entity.MemberId)).ToList());

        foreach (var entry in dbContext.ChangeTracker.Entries<WarehouseTask>())
        {
            if (entry.State is EntityState.Detached or EntityState.Deleted)
            {
                continue;
            }

            _taskNotices.Observe(
                entry.Entity.Id,
                () => entry.State == EntityState.Added ? null : OriginalSnapshotOf(entry),
                newEvents.TryGetValue(entry.Entity.Id, out var facts) ? facts : []);
        }
    }

    private static TaskSnapshot OriginalSnapshotOf(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<WarehouseTask> entry) =>
        new(
            entry.Entity.TenantId,
            entry.Entity.Id,
            entry.Entity.Number,
            entry.Property(task => task.WarehouseId).OriginalValue.Value,
            entry.Property(task => task.Status).OriginalValue,
            entry.Property(task => task.AssignedMemberId).OriginalValue,
            entry.Property(task => task.ClaimedByMemberId).OriginalValue,
            entry.Property(task => task.Urgent).OriginalValue,
            entry.Entity.Type,
            entry.Property(task => task.OfferExpiresAt).OriginalValue is not null);

    private Func<Guid, TaskSnapshot?> FinalSnapshotsOf()
    {
        var finals = dbContext.ChangeTracker.Entries<WarehouseTask>()
            .Where(entry => entry.State is not (EntityState.Detached or EntityState.Deleted))
            .ToDictionary(entry => entry.Entity.Id, entry => TaskSnapshot.Of(entry.Entity));
        return taskId => finals.GetValueOrDefault(taskId);
    }

    private async Task PublishLiveAsync(TaskNoticePlan plan)
    {
        foreach (var notice in plan.Live)
        {
            try
            {
                await memberPublisher.PublishToMemberAsync(
                    notice.TenantId, notice.MemberId, WmsRealtimeEvents.TaskChanged,
                    new { taskId = notice.TaskId, kind = notice.Kind }, CancellationToken.None);
            }
            catch (Exception exception)
            {
                WmsRealtimeLog.MemberNoticeFailed(logger, notice.TenantId, notice.MemberId, notice.TaskId, exception);
            }
        }

        foreach (var touch in plan.Warehouses)
        {
            // El coalescedor no lanza: publica por su cuenta, con su propio log.
            warehouseNotices.Notify(touch.TenantId, touch.WarehouseId);
        }
    }

    private async Task<int> PersistAsync(CancellationToken cancellationToken)
    {
        ObserveTasks();
        ObserveAvailability();

        // Propio y no el automático de EF: la consulta del 23505 necesita la transacción viva, sin depender de una opción del contexto.
        // Sin transacción explícita no hace falta: SaveChanges ya revirtió la suya.
        var transaction = dbContext.Database.CurrentTransaction;
        if (transaction is not null)
        {
            await transaction.CreateSavepointAsync(BeforeSavingSavepoint, cancellationToken);
        }

        try
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }
        // Traducido acá y no en Application, que no referencia EF Core.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The record changed while the update was being committed.",
                exception);
        }
        // Por nombre de índice y no por 23505: dos peticiones a la vez pasan la comprobación previa del handler y sólo la base las
        // distingue, y cada índice dice qué campo hay que corregir.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.WarehouseCodeIndex))
        {
            throw new WmsDomainException(WmsErrorCodes.WarehouseCodeTaken, "A warehouse with this code already exists.", exception);
        }
        // Último recurso: el lock por tenant de quien elige o provisiona la principal serializa los cambios; sólo llega si algo marcó
        // una principal por fuera de ese camino. Se relee y se vuelve a elegir.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.WarehousePrincipalIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The principal warehouse was changed by another request.", exception);
        }
        // T6 (V-20, revisión del Bloque 2): dos transacciones aseguran a la vez la HANDLING de una bodega que un pod viejo creó sin ella. La
        // segunda choca al confirmar la primera, por IX_locations_handling o por el código (HANDLING ya tomado): es una carrera, no un código
        // repetido del usuario. Reintentar encuentra la que quedó.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.LocationHandlingIndex)
            || (UniqueViolation.Is(exception, WmsDbContext.LocationCodeIndex)
                && exception.Entries.Any(entry => entry.Entity is Location { Role: LocationRole.Handling } && entry.State == EntityState.Added)))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict", "The warehouse handling location was created by another request.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.LocationCodeIndex))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationCodeTaken, "A location with this code already exists in the warehouse.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.OwnerSelfIndex))
        {
            throw new WmsDomainException(WmsErrorCodes.OwnerSelfExists, "The tenant already has a self owner.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.UomPrimaryKey))
        {
            throw new WmsDomainException(WmsErrorCodes.UomCodeTaken, "A unit of measure with this code already exists.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.ConversionCodeIndex))
        {
            throw new WmsDomainException(WmsErrorCodes.ProfileConversionDuplicate, "The conversion code is repeated.", exception);
        }
        // Dos peticiones crearon el mismo lote a la vez: ya existe, recarga.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.LotCodeIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The lot was created by another request.", exception);
        }
        // Spec serie §5.3.4: dos recepciones (o altas) registraron la misma serie a la vez. La otra ya la puso en stock.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.SerialUnitIndex))
        {
            throw new WmsDomainException(
                WmsErrorCodes.SerialAlreadyInStock, "Esa serie ya está en el inventario: revisa el número.", exception);
        }
        // Último recurso: el lock bloqueante de la numeración serializa las propuestas, así que sólo llega si algo numeró por fuera.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.AdjustmentNumberIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The adjustment number was taken by another request.", exception);
        }
        // Último recurso, como el de tareas: el lock de la numeración y el del operario serializan primero.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.IncidentNumberIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The incident number was taken by another request.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.IncidentOperationKeyIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The incident for this operation key already exists.", exception);
        }
        // Último recurso: el candado por tenant de las etiquetas RFID serializa las asociaciones; sólo llega si algo escribe sin él.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, RfidTagModel.TenantEpcIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The RFID tag was assigned by another request.", exception);
        }
        // Recepción (spec T3a §12 B2). Último recurso en los tres: los candados (por orden, por documento, por fila de la recepción)
        // serializan primero. Un solo documento abierto por orden y una sola recepción en conteo por documento: se relee y se reintenta.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.InboundOpenSourceIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The inbound document of this order was opened by another request.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.ReceiptCountingIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The document already has a receipt being counted.", exception);
        }
        // La misma Idempotency-Key de un conteo llegó dos veces a la vez: el índice la frena. El filtro del API relee el recibo de la
        // ganadora y repite su respuesta, igual que con la PK del recibo de operaciones.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.ReceiptCountOperationKeyIndex))
        {
            var count = exception.Entries.Select(entry => entry.Entity).OfType<Modules.Wms.Domain.Inbound.ReceiptCount>().FirstOrDefault();
            throw new OperationReplayedException(count?.TenantId ?? Guid.Empty, count?.OperationKey ?? string.Empty);
        }
        // El operario ya tenía otra tarea en curso: el lock del handler lo evita al pedir la siguiente, pero reanudar una confirmación
        // tardía llega hasta acá.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.TaskMemberInProgressIndex))
        {
            throw new TaskMemberBusyException(null, exception);
        }
        // T6 §5.6: dos Pick abiertos del mismo pedido. El planificador corre bajo el candado del documento, así que llegar acá es un defecto.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.TaskOpenPickIndex))
        {
            throw new InvalidOperationException("An outbound order already has an open pick task.", exception);
        }
        // T7 §7: dos Pack abiertos del mismo pedido, la última red detrás de OutboundPackPlanner. También es un defecto.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.TaskOpenPackIndex))
        {
            throw new InvalidOperationException("An outbound order already has an open pack task.", exception);
        }
        // Perfil operativo (spec 2026-12-07 §3.5): el candado `operating-profile:{id}` serializa guardar y activar; llegar acá es que
        // alguien escribió sin él (número repetido o dos activas), igual que PK_settings.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, OperatingProfileModel.NumberIndex)
            || UniqueViolation.Is(exception, OperatingProfileModel.ActiveIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The operating profile was changed by another request.", exception);
        }
        // Último recurso, como el número de ajuste: el lock de la numeración serializa las creaciones.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.TaskNumberIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The task number was taken by another request.", exception);
        }
        // Dos peticiones con la misma Idempotency-Key a la vez: la PK del recibo frena a la segunda. El filtro del API releerá el recibo
        // de la ganadora cuando el handler haya deshecho su transacción.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.OperationReceiptPrimaryKey))
        {
            var receipt = exception.Entries.Select(entry => entry.Entity).OfType<OperationReceipt>().FirstOrDefault();
            throw new OperationReplayedException(receipt?.TenantId ?? Guid.Empty, receipt?.IdempotencyKey ?? string.Empty);
        }
        // Spec WMS 2026-11-28 §4.7: dos peticiones que crean la fila de ajustes del tenant a la vez (las dos leyeron «sin fila», versión 0):
        // la perdedora es el mismo 412 de una versión vieja, no un 500.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.SettingsPrimaryKey))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The settings were created by another request.", exception);
        }
        // Spec 2026-11-30 §7.2 (revisión I-1 de R2): la fila del modo de un tipo ya la escribió otra petición entre la lectura y el guardado
        // (el INSERT puede ir antes del UPDATE con la versión), o la escribió un pod más nuevo con un modo que este build salta al leer.
        // Las dos son «recarga», el mismo 412 de una versión vieja, no un 500.
        // Spec 2026-12-01 §7.1: el horario de una bodega lo crea quien tiene el candado shift-schedule:{id}; si dos lo crearan a la vez sin
        // él, la perdedora es el mismo 412 de una versión vieja, no un 500.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, ShiftModel.SchedulePrimaryKey))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The shift schedule was created by another request.", exception);
        }
        // Spec 2026-12-06 §2.7: el plano de una bodega lo crea quien tiene el candado warehouse-layout:{id}; si dos lo crearan a la vez sin él (las
        // dos leyeron «sin plano», versión 0), la perdedora es el mismo 412 de una versión vieja. El índice único de la ubicación sólo llega
        // si algo escribió por fuera del candado: lo mismo, es «recarga».
        catch (DbUpdateException exception) when (UniqueViolation.Is(
            exception, WarehouseLayoutModel.LayoutPrimaryKey, WarehouseLayoutModel.ElementLocationIndex))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The warehouse layout was changed by another request.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.AssignmentModePrimaryKey))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The assignment mode was written by another request.", exception);
        }
        // Dos peticiones que crean la regla de la misma fuente a la vez (las dos leyeron «sin fila», versión 0): la perdedora es el mismo 412.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.OutboundRulePrimaryKey))
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The outbound rule was created by another request.", exception);
        }
        // Dos peticiones que crean el mismo perfil a la vez: las dos miraron, ninguna vio la fila y las dos arman perfil e identificadores.
        // Sólo una gana. Según el orden del guardado la perdedora tropieza con la clave del perfil o con el índice de identificadores, y
        // ambos son lo mismo: «ya existe, recarga» (412), no un 500 ni un «código ya asignado» que culpa al usuario.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.VariantProfilePrimaryKey))
        {
            throw LostProfileRace(exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, WmsDbContext.IdentifierValueIndex))
        {
            // Un código de barras que ya es de otra variante también llega acá y ése sí es del usuario: lo distingue que el perfil que
            // esta petición quería crear ya exista en la base.
            if (await AProfileBeingCreatedAlreadyExistsAsync(transaction, cancellationToken))
            {
                throw LostProfileRace(exception);
            }

            throw new WmsDomainException(WmsErrorCodes.IdentifierValueTaken, "This identifier is already assigned.", exception);
        }
        // Equipos de picking (spec 2026-12-07 §3.3): por nombre de índice, sin comprobación previa en el handler; el índice es la única
        // autoridad (dos peticiones a la vez la pasarían). 409 y no 422: el contrato los pide así.
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, EquipmentModel.TypeNameIndex))
        {
            throw new ResourceConflictException(
                WmsErrorCodes.EquipmentTypeNameTaken, "An equipment type with this name already exists.", exception);
        }
        catch (DbUpdateException exception) when (UniqueViolation.Is(exception, EquipmentModel.CodeIndex))
        {
            throw new ResourceConflictException(
                WmsErrorCodes.EquipmentCodeTaken, "A piece of equipment with this code already exists in the warehouse.", exception);
        }
        // 23001 (borrar un tipo con equipos, RESTRICT) es «en uso»; 23503 (guardar un equipo cuyo tipo se borró en paralelo) es un
        // TypeId que ya no existe: el mismo 422 de campo que el handler da cuando el tipo no está.
        catch (DbUpdateException exception) when (ForeignKeyViolation.Is(exception, EquipmentModel.TypeForeignKey))
        {
            if (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                throw new FluentValidation.ValidationException(
                    [new FluentValidation.Results.ValidationFailure("TypeId", "The equipment type does not exist.")]);
            }

            throw new WmsDomainException(WmsErrorCodes.EquipmentTypeInUse, "The equipment type has equipment and cannot be removed.", exception);
        }
        // Borrar el padre de una FK RESTRICT da 23001, no 23503: ForeignKeyViolation reconoce las dos.
        catch (DbUpdateException exception) when (ForeignKeyViolation.Is(exception, WmsDbContext.LocationParentForeignKey))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationHasChildren, "The location still has child locations.", exception);
        }
        // Una ubicación o un dueño con movimientos no se borra, se desactiva (§11.2): aunque el saldo sea cero, el historial la usa.
        catch (DbUpdateException exception) when (WmsDbContext.LocationReferenceForeignKeys.Any(name => ForeignKeyViolation.Is(exception, name)))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationHasStock, "The location has stock movements and cannot be removed.", exception);
        }
        catch (DbUpdateException exception) when (WmsDbContext.OwnerReferenceForeignKeys.Any(name => ForeignKeyViolation.Is(exception, name)))
        {
            throw new WmsDomainException(WmsErrorCodes.OwnerHasStock, "The owner has stock movements and cannot be removed.", exception);
        }
        // §24.2: el código no tiene cómo llegar acá, el ledger sólo inserta. Si llega es un incidente, no un error del usuario.
        catch (Exception exception) when (IsLedgerMutation(exception))
        {
            LogLedgerMutationAttempted(logger, exception);
            throw new WmsDomainException(WmsErrorCodes.LedgerImmutable, "Los movimientos no se modifican: se compensan con otro movimiento.", exception);
        }
    }

    private static bool IsLedgerMutation(Exception exception) =>
        (exception as PostgresException ?? exception.InnerException as PostgresException) is { MessageText: WmsErrorCodes.LedgerImmutable };

    private static RequestConcurrencyException LostProfileRace(DbUpdateException exception) =>
        new("concurrency.conflict", "The profile was created by another request while this one was being saved.", exception);

    // Corre después de que SaveChanges falló. Sin transacción explícita, SaveChanges ya revirtió la suya; con una abierta, el 23505 la
    // dejó abortada y hay que volver al savepoint antes de consultar, o esto fallaría con 25P02 en lugar de contestar.
    private async Task<bool> AProfileBeingCreatedAlreadyExistsAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.RollbackToSavepointAsync(BeforeSavingSavepoint, cancellationToken);
        }

        var adding = dbContext.ChangeTracker.Entries<VariantLogisticsProfile>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => (entry.Entity.TenantId, entry.Entity.VariantId))
            .ToList();
        foreach (var (tenantId, variantId) in adding)
        {
            // Sin rastreo: la entidad Added con la misma clave no cuenta, se pregunta a la base.
            if (await dbContext.VariantProfiles.AsNoTracking().AnyAsync(p => p.TenantId == tenantId && p.VariantId == variantId, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }
}
