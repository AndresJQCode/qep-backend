using System.Diagnostics;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

public sealed record OperatorLineRequest(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    string DeviceId,
    DateTimeOffset OccurredAt,
    string Action,
    object RawCommand,
    decimal? Quantity);

public sealed record OperatorLineContext(
    WarehouseTask Task,
    WarehouseTaskLine Line,
    Guid MemberId,
    LeaseCheck Lease,
    bool MemberIsBusy,
    string OperationKey,
    DateTimeOffset Now);

/// <summary>Spec T6 §5.5.3 (V-18): una acción del operario sobre la tarea entera, sin línea (entregar un <c>Pick</c>).</summary>
public sealed record OperatorTaskRequest(
    Guid TenantId,
    Guid TaskId,
    Guid LeaseToken,
    string DeviceId,
    DateTimeOffset OccurredAt,
    string Action,
    object RawCommand);

public sealed record OperatorTaskContext(
    WarehouseTask Task,
    Guid MemberId,
    LeaseCheck Lease,
    bool MemberIsBusy,
    string OperationKey,
    DateTimeOffset Now);

/// <summary>
/// El molde de toda acción del operario sobre una línea (confirmar, faltante, conteo, tomar) o sobre la tarea (entregar): clave IK →
/// membresía → transacción → lock del operario → candado del documento (sólo una tarea de un pedido de salida) → lock de la tarea (404) →
/// carga → lock de sus dependientes → permiso del tipo → lease → línea (404, si la acción es de una línea) → DA-32 → la acción → cierre →
/// componer → recibo → guardar. Una sola llamada al ledger por transacción, dentro de la acción.
/// </summary>
public sealed class OperatorLineRunner(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IdempotencyScope scope,
    IOperationReceipts receipts,
    IWarehouseTaskRepository tasks,
    OperatorTaskGuard guard,
    IWmsConfirmMetrics metrics,
    IClock clock,
    WarehouseTaskDtoComposer composer,
    TaskClosedNotifier closed,
    TaskIncidentRecorder recorder,
    TaskDocumentLock documentLock)
{
    /// <summary>La ruta exige <c>wms.document.read</c>; se comprueba antes del validador.</summary>
    public Task AuthorizeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        authorization.EnsureAsync(executionContext, tenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

    /// <summary>Lo que la acción de un <c>Replenish</c> o de un <c>Pick</c> (T6 §5.6) toma antes de llamar al ledger: el lock de la numeración de
    /// tareas. Cerrar la tarea puede correr la estrategia otra vez (la reposición quedó corta, o el pedido le crea el siguiente <c>Pick</c>) y
    /// crear otra, que numera; spec T5 §6.6 pone las numeraciones antes que los saldos, y el ledger bloquea saldos. Las demás tareas no lo
    /// toman (no pagan nada).</summary>
    public Task LockNumberingBeforeLedgerAsync(OperatorLineContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return LockNumberingBeforeLedgerAsync(context.Task, cancellationToken);
    }

    /// <inheritdoc cref="LockNumberingBeforeLedgerAsync(OperatorLineContext, CancellationToken)"/>
    public Task LockNumberingBeforeLedgerAsync(OperatorTaskContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return LockNumberingBeforeLedgerAsync(context.Task, cancellationToken);
    }

    private Task LockNumberingBeforeLedgerAsync(WarehouseTask task, CancellationToken cancellationToken) =>
        // T7 (plan V-9): el faltante de un Pack re-asigna y puede crear un Pick; el de la línea «traer» de una Exchange también, y su cierre corre
        // el planificador del Pack. T8 §5.5: el cierre de un CrossDock puede crear un Putaway de devolución, re-asignar y crear el Pack.
        task.Type is WarehouseTaskType.Replenish or WarehouseTaskType.Pick or WarehouseTaskType.Pack or WarehouseTaskType.Exchange
            or WarehouseTaskType.CrossDock
            ? tasks.LockNumberingAsync(task.TenantId, cancellationToken)
            : Task.CompletedTask;

    /// <param name="apply">La acción propia: muta la tarea y, si mueve stock, hace la única llamada al ledger.</param>
    public Task<TaskDto> RunAsync(
        OperatorLineRequest request,
        Func<OperatorLineContext, CancellationToken, Task> apply,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(apply);
        return RunCoreAsync(
            new Core(
                request.TenantId, request.TaskId, request.LineId, request.LeaseToken, request.DeviceId, request.OccurredAt, request.Action,
                request.RawCommand, request.Quantity),
            (core, ct) => apply(
                new OperatorLineContext(core.Task, core.Line!, core.MemberId, core.Lease, core.MemberIsBusy, core.OperationKey, core.Now), ct),
            cancellationToken);
    }

    /// <summary>V-18: el mismo molde para una acción sobre la tarea entera (entregar). El lease perdido deja la novedad sin línea
    /// (<see cref="TaskIncidentRecorder.RecordSyncConflictAsync"/> la acepta nula).</summary>
    public Task<TaskDto> RunTaskAsync(
        OperatorTaskRequest request,
        Func<OperatorTaskContext, CancellationToken, Task> apply,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(apply);
        return RunCoreAsync(
            new Core(
                request.TenantId, request.TaskId, null, request.LeaseToken, request.DeviceId, request.OccurredAt, request.Action,
                request.RawCommand, null),
            (core, ct) => apply(
                new OperatorTaskContext(core.Task, core.MemberId, core.Lease, core.MemberIsBusy, core.OperationKey, core.Now), ct),
            cancellationToken);
    }

    private sealed record Core(
        Guid TenantId,
        Guid TaskId,
        Guid? LineId,
        Guid LeaseToken,
        string DeviceId,
        DateTimeOffset OccurredAt,
        string Action,
        object RawCommand,
        decimal? Quantity);

    private sealed record CoreContext(
        WarehouseTask Task,
        WarehouseTaskLine? Line,
        Guid MemberId,
        LeaseCheck Lease,
        bool MemberIsBusy,
        string OperationKey,
        DateTimeOffset Now);

    private async Task<TaskDto> RunCoreAsync(
        Core request,
        Func<CoreContext, CancellationToken, Task> apply,
        CancellationToken cancellationToken)
    {
        var key = scope.Key ?? throw new InvalidOperationException("A task line action must run behind an idempotency key.");
        var member = await caller.RequireAsync(request.TenantId, cancellationToken);

        var started = Stopwatch.GetTimestamp();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(TaskMemberLocks.For(member), cancellationToken);
        // Spec T5 §6.6: el documento de un pedido de salida va antes que la fila de la tarea.
        await documentLock.TakeAsync(request.TenantId, request.TaskId, cancellationToken);
        if (!await tasks.LockAsync(request.TenantId, request.TaskId, cancellationToken))
        {
            throw WmsNotFound.Task(request.TaskId);
        }

        var task = await tasks.GetAsync(request.TenantId, request.TaskId, cancellationToken)
            ?? throw WmsNotFound.Task(request.TaskId);
        // Spec T5 §5.7: la tarea, luego sus dependientes (por id), luego los saldos. Sólo un tipo que puede tener dependientes paga la consulta.
        if (TaskTypePolicy.CanHaveDependents(task.Type))
        {
            await tasks.LockDependentsAsync(request.TenantId, request.TaskId, cancellationToken);
        }

        await guard.EnsureCanPerformAsync(request.TenantId, task, cancellationToken);
        var now = clock.UtcNow;

        // Spec §6.7 y DA-48: la acción rechazada queda como novedad aunque el hecho no se aplique. La transacción sólo tiene la
        // novedad (nada más se tocó), así que guardarla y lanzar después no deja nada a medias. El filtro IK no encuentra recibo y
        // devuelve este 409 tal cual; un reintento con la misma clave no duplica la novedad (operation_key, bajo el lock del operario).
        var lease = task.CheckLease(member, request.LeaseToken);
        if (lease == LeaseCheck.Lost)
        {
            // Sólo quien tuvo el reclamo deja novedad (decisión del agente, por confirmar): con cualquier token y una clave nueva cada
            // vez, cualquiera con el permiso inundaría la bandeja. Para el resto es el mismo 409 y no se guarda nada.
            if (await tasks.HasMemberClaimedAsync(request.TenantId, request.TaskId, member, cancellationToken))
            {
                await recorder.RecordSyncConflictAsync(
                    task,
                    request.LineId is { } lineId ? task.FindLine(lineId) : null,
                    member,
                    request.DeviceId,
                    key,
                    request.Action,
                    request.RawCommand,
                    request.Quantity,
                    request.OccurredAt,
                    now,
                    cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }

            throw new TaskLeaseLostException(resumable: false);
        }

        // El dominio trata una línea ajena como error de cableado: el 404 sale de acá.
        var line = request.LineId is { } wanted ? task.FindLine(wanted) ?? throw WmsNotFound.TaskLine(wanted) : null;
        // V-2(b), revisión del Bloque 2: quien tiene mercancía en la mano en otra tarea (una NeedsRecovery suya) no reanuda ésta por una
        // acción tardía; es el mismo 409 que claim y next, con el id de la NeedsRecovery. Así nunca tiene dos NeedsRecovery ni una y otra
        // en curso.
        if (lease == LeaseCheck.Resumable
            && await tasks.FindNeedsRecoveryOfMemberAsync(request.TenantId, member, cancellationToken) is { } held
            && held.Id != task.Id)
        {
            throw new TaskMemberBusyException(held.Id);
        }

        // DA-32: bajo el lock de la persona, si mientras tanto tomó otra tarea ésta no vuelve a InProgress. Lo que movió en el piso se
        // anota igual.
        var busy = lease == LeaseCheck.Resumable
            && await tasks.FindInProgressOfMemberAsync(request.TenantId, member, cancellationToken) is not null;
        var before = task.Status;

        await apply(new CoreContext(task, line, member, lease, busy, key, now), cancellationToken);
        await closed.NotifyIfClosedAsync(
            before, new TaskClosed(task, member, key, request.OccurredAt, now), cancellationToken);

        var dto = await composer.ComposeAsync(task, member, withEvents: false, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        metrics.RecordConfirmDuration(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return dto;
    }
}
