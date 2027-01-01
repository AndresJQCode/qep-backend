using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Tasks;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// El molde de las acciones del supervisor: autoriza → bloquea la fila → carga (404) → autoriza con dueño y bodega → versión (412) →
/// muta → avisa el cierre → audita → compone → guarda. El bloqueo va antes de cargar, como en las rutas del operario: así una acción
/// nunca se cruza con una confirmación a medias (la tarea siempre se bloquea antes que sus líneas y que los saldos) y la versión se
/// compara con la fila vigente.
/// </summary>
public sealed class SupervisorTaskRunner(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseTaskRepository tasks,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    WmsCaller caller,
    WarehouseTaskDtoComposer composer,
    TaskClosedNotifier closed,
    TaskDocumentLock documentLock)
{
    public Task AuthorizeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        authorization.EnsureAsync(executionContext, tenantId, WmsPermissions.TaskManage, ct: cancellationToken);

    /// <param name="mutate">Recibe la tarea, la membresía que actúa y la hora.</param>
    /// <param name="fields">Lo propio de la acción para la auditoría; el dueño y el número se agregan acá.</param>
    /// <param name="precondition">Lo que haya que consultar antes de mutar, ya con la tarea bloqueada.</param>
    /// <param name="afterMutate">T6 (V-16): lo asíncrono que la acción hace después de mutar y antes del cierre (soltar lo no tomado de un
    /// <c>Pick</c> cancelado), con la tarea, la membresía que actúa y la hora.</param>
    public async Task<TaskDto> RunAsync(
        Guid tenantId,
        Guid taskId,
        long version,
        string auditAction,
        Action<WarehouseTask, Guid, DateTimeOffset> mutate,
        IReadOnlyDictionary<string, string?> fields,
        CancellationToken cancellationToken,
        Func<WarehouseTask, Task>? precondition = null,
        Func<WarehouseTask, Guid, DateTimeOffset, Task>? afterMutate = null)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        ArgumentNullException.ThrowIfNull(fields);
        await AuthorizeAsync(tenantId, cancellationToken);
        var actor = await caller.RequireAsync(tenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await documentLock.TakeAsync(tenantId, taskId, cancellationToken);
        if (!await tasks.LockAsync(tenantId, taskId, cancellationToken))
        {
            throw WmsNotFound.Task(taskId);
        }

        var task = await tasks.GetAsync(tenantId, taskId, cancellationToken) ?? throw WmsNotFound.Task(taskId);
        if (TaskTypePolicy.CanHaveDependents(task.Type))
        {
            await tasks.LockDependentsAsync(tenantId, taskId, cancellationToken);
        }

        await authorization.EnsureAsync(
            executionContext, tenantId, WmsPermissions.TaskManage, task.OwnerId.Value, task.WarehouseId.Value, cancellationToken);
        WmsVersions.Ensure(task.Version, version);
        if (precondition is not null)
        {
            await precondition(task);
        }

        var now = clock.UtcNow;
        var before = task.Status;
        mutate(task, actor, now);
        if (afterMutate is not null)
        {
            await afterMutate(task, actor, now);
        }

        await closed.NotifyIfClosedAsync(before, new TaskClosed(task, actor, null, now, now), cancellationToken);

        var changed = new Dictionary<string, string?>(fields)
        {
            ["ownerId"] = task.OwnerId.Value.ToString(),
            ["number"] = task.Number,
        };
        auditRecorder.Record(
            tenantId, executionContext.SubjectId, WmsActorType.Human, auditAction, Resources.Task, task.Id.ToString(), changed, now);

        var dto = await composer.ComposeAsync(task, viewerMemberId: null, withEvents: false, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    internal static Dictionary<string, string?> ReasonFields(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? [] : new() { ["reason"] = reason.Trim() };
}

internal static class TaskReasonRules
{
    public static IRuleBuilderOptions<T, string?> MustFitATaskReason<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(reason => reason is null || reason.Trim().Length <= WarehouseTask.ReasonMaxLength)
            .WithMessage($"The reason has at most {WarehouseTask.ReasonMaxLength} characters.")
            .MustNotHaveNullCharacter("El motivo");

    public static IRuleBuilderOptions<T, string> MustBeARequiredTaskReason<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(reason => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= WarehouseTask.ReasonMaxLength)
            .WithMessage($"The reason is required and has at most {WarehouseTask.ReasonMaxLength} characters.")
            .MustNotHaveNullCharacter("El motivo");
}

public sealed record PublishTaskCommand(Guid TenantId, Guid TaskId, long Version) : ICommand<TaskDto>;

public sealed class PublishTaskHandler(SupervisorTaskRunner runner) : ICommandHandler<PublishTaskCommand, TaskDto>
{
    public Task<TaskDto> HandleAsync(PublishTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return runner.RunAsync(
            command.TenantId,
            command.TaskId,
            command.Version,
            TaskPublished,
            (task, actor, now) => task.Publish(actor, now),
            new Dictionary<string, string?>(),
            cancellationToken);
    }
}

public sealed record HoldTaskCommand(Guid TenantId, Guid TaskId, long Version, string? Reason) : ICommand<TaskDto>;

public sealed class HoldTaskValidator : AbstractValidator<HoldTaskCommand>
{
    public HoldTaskValidator() => RuleFor(command => command.Reason).MustFitATaskReason();
}

public sealed class HoldTaskHandler(SupervisorTaskRunner runner, IValidator<HoldTaskCommand> validator)
    : ICommandHandler<HoldTaskCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(HoldTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        return await runner.RunAsync(
            command.TenantId,
            command.TaskId,
            command.Version,
            TaskHeld,
            (task, actor, now) => task.Hold(actor, command.Reason, now),
            SupervisorTaskRunner.ReasonFields(command.Reason),
            cancellationToken);
    }
}

public sealed record AssignTaskCommand(Guid TenantId, Guid TaskId, Guid MemberId, long Version, string? Reason) : ICommand<TaskDto>;

/// <summary>Que el motivo sea obligatorio al reasignar una tarea en curso lo decide el dominio, que ve el estado.</summary>
public sealed class AssignTaskValidator : AbstractValidator<AssignTaskCommand>
{
    public AssignTaskValidator()
    {
        RuleFor(command => command.MemberId).NotEmpty();
        RuleFor(command => command.Reason).MustFitATaskReason();
    }
}

/// <summary>Asignar, o reasignar una tarea en curso, que revoca el lease de quien la tiene (spec §6.5).</summary>
public sealed class AssignTaskHandler(
    SupervisorTaskRunner runner, IWmsMemberDirectory members, IIncidentRepository incidents, IValidator<AssignTaskCommand> validator)
    : ICommandHandler<AssignTaskCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(AssignTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var fields = SupervisorTaskRunner.ReasonFields(command.Reason);
        fields["assignedMemberId"] = command.MemberId.ToString();
        return await runner.RunAsync(
            command.TenantId,
            command.TaskId,
            command.Version,
            TaskAssigned,
            (task, actor, now) => task.Assign(command.MemberId, actor, command.Reason, now),
            fields,
            cancellationToken,
            async task =>
            {
                if (!await members.CanPerformAsync(
                    command.TenantId, command.MemberId, TaskTypePermissions.For(task.Type), cancellationToken))
                {
                    throw new WmsDomainException(
                        WmsErrorCodes.TaskAssigneeNotEligible,
                        "Esa persona no está activa o no tiene permiso para hacer esta tarea.");
                }

                // Decisión 33: tampoco el supervisor le asigna a quien reportó la novedad el Count que la verifica.
                await CountSelfVerificationRule.EnsureNotReporterAsync(
                    incidents, command.TenantId, task, command.MemberId, cancellationToken);
            });
    }
}

public sealed record UnassignTaskCommand(Guid TenantId, Guid TaskId, long Version) : ICommand<TaskDto>;

public sealed class UnassignTaskHandler(SupervisorTaskRunner runner) : ICommandHandler<UnassignTaskCommand, TaskDto>
{
    public Task<TaskDto> HandleAsync(UnassignTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return runner.RunAsync(
            command.TenantId,
            command.TaskId,
            command.Version,
            TaskUnassigned,
            (task, actor, now) => task.Unassign(actor, now),
            new Dictionary<string, string?>(),
            cancellationToken);
    }
}

public sealed record ChangeTaskPriorityCommand(Guid TenantId, Guid TaskId, int Priority, bool Urgent, long Version)
    : ICommand<TaskDto>;

public sealed class ChangeTaskPriorityValidator : AbstractValidator<ChangeTaskPriorityCommand>
{
    public ChangeTaskPriorityValidator() =>
        RuleFor(command => command.Priority).InclusiveBetween(WarehouseTask.MinPriority, WarehouseTask.MaxPriority);
}

public sealed class ChangeTaskPriorityHandler(SupervisorTaskRunner runner, IValidator<ChangeTaskPriorityCommand> validator)
    : ICommandHandler<ChangeTaskPriorityCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(ChangeTaskPriorityCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        return await runner.RunAsync(
            command.TenantId,
            command.TaskId,
            command.Version,
            TaskPriorityChanged,
            (task, actor, now) => task.ChangePriority(command.Priority, command.Urgent, actor, now),
            new Dictionary<string, string?>
            {
                ["priority"] = command.Priority.ToString(CultureInfo.InvariantCulture),
                ["urgent"] = command.Urgent ? "true" : "false",
            },
            cancellationToken);
    }
}

public sealed record CancelTaskCommand(Guid TenantId, Guid TaskId, string Reason, long Version) : ICommand<TaskDto>
{
    // Un motivo ausente llega null: se vuelve vacío para que lo atrape el validador.
    public static CancelTaskCommand From(Guid tenantId, Guid taskId, CancelTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, taskId, request.Reason ?? string.Empty, request.Version);
    }
}

public sealed class CancelTaskValidator : AbstractValidator<CancelTaskCommand>
{
    public CancelTaskValidator() => RuleFor(command => command.Reason).MustBeARequiredTaskReason();
}

/// <summary>Cancelar la tarea. En un <c>Pick</c> de un pedido de salida lo no tomado de cada línea que estaba abierta se suelta, sin re-asignar
/// (T6 §5.9, D-16).</summary>
public sealed class CancelTaskHandler(
    SupervisorTaskRunner runner,
    PickCancellationReleaser pickReleaser,
    PackCancellationResync packResync,
    ExchangeCancellationReleaser exchangeReleaser,
    IValidator<CancelTaskCommand> validator)
    : ICommandHandler<CancelTaskCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(CancelTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        IReadOnlyList<Guid> open = [];
        return await runner.RunAsync(
            command.TenantId,
            command.TaskId,
            command.Version,
            TaskCancelled,
            (task, actor, now) =>
            {
                open = [.. task.Lines.Where(line => line.Status == TaskLineStatus.Open).Select(line => line.Id)];
                task.Cancel(command.Reason, actor, now);
            },
            SupervisorTaskRunner.ReasonFields(command.Reason),
            cancellationToken,
            afterMutate: async (task, actor, now) =>
            {
                await pickReleaser.ReleaseAsync(task, open, actor, now, cancellationToken);
                await exchangeReleaser.ReleaseAsync(task, open, actor, now, cancellationToken);
                await packResync.ResyncAsync(task, actor, now, cancellationToken);
            });
    }
}

public sealed record CancelTaskLineCommand(Guid TenantId, Guid TaskId, Guid LineId, string Reason, long Version) : ICommand<TaskDto>
{
    public static CancelTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, CancelTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, taskId, lineId, request.Reason ?? string.Empty, request.Version);
    }
}

public sealed class CancelTaskLineValidator : AbstractValidator<CancelTaskLineCommand>
{
    public CancelTaskLineValidator() => RuleFor(command => command.Reason).MustBeARequiredTaskReason();
}

/// <summary>Cancelar una línea. En un <c>Pick</c> de un pedido de salida lo que la línea no tomó se suelta, sin re-asignar (T6 §5.9, D-16).</summary>
public sealed class CancelTaskLineHandler(
    SupervisorTaskRunner runner,
    PickCancellationReleaser pickReleaser,
    PackCancellationResync packResync,
    ExchangeCancellationReleaser exchangeReleaser,
    IValidator<CancelTaskLineCommand> validator)
    : ICommandHandler<CancelTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(CancelTaskLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var fields = SupervisorTaskRunner.ReasonFields(command.Reason);
        fields["lineId"] = command.LineId.ToString();
        return await runner.RunAsync(
            command.TenantId,
            command.TaskId,
            command.Version,
            TaskLineCancelled,
            (task, actor, now) =>
            {
                // El dominio trata una línea ajena como error de cableado: el 404 sale de acá.
                if (task.FindLine(command.LineId) is null)
                {
                    throw WmsNotFound.TaskLine(command.LineId);
                }

                task.CancelLine(command.LineId, command.Reason, actor, now);
            },
            fields,
            cancellationToken,
            afterMutate: async (task, actor, now) =>
            {
                await pickReleaser.ReleaseAsync(task, [command.LineId], actor, now, cancellationToken);
                await exchangeReleaser.ReleaseAsync(task, [command.LineId], actor, now, cancellationToken);
                await packResync.ResyncAsync(task, actor, now, cancellationToken);
            });
    }
}
