using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Aplanado (S25). <c>OwnerId</c> nulo es «el Self del tenant» (con <c>HandlingUnitId</c>, el dueño de la placa). <c>Lines</c> nunca
/// llega nulo.</summary>
public sealed record CreatePutawayTaskCommand(
    Guid TenantId,
    Guid WarehouseId,
    Guid? OwnerId,
    string? Note,
    IReadOnlyList<PutawayTaskLineRequest> Lines,
    Guid? HandlingUnitId = null) : ICommand<TaskDto>
{
    public static CreatePutawayTaskCommand From(Guid tenantId, CreatePutawayTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, request.WarehouseId, request.OwnerId, request.Note, request.Lines ?? [], request.HandlingUnitId);
    }
}

/// <summary>El dominio ya valida casi todo, pero con un código o con un <see cref="ArgumentException"/> (la nota larga sería un 500):
/// el validador da el 422 <c>validation.failed</c> con el campo.</summary>
public sealed class CreatePutawayTaskValidator : AbstractValidator<CreatePutawayTaskCommand>
{
    // La columna es numeric(18,6): una cantidad mayor desbordaría en la base.
    private const decimal QuantityLimit = 1_000_000_000_000m;

    public CreatePutawayTaskValidator()
    {
        RuleFor(command => command.Note)
            .Must(note => note is null || note.Trim().Length <= WarehouseTask.NoteMaxLength)
            .WithMessage($"The note has at most {WarehouseTask.NoteMaxLength} characters.");
        // T4b §5.7: exactamente uno de los dos, líneas o placa; el error va en los dos campos.
        RuleFor(command => command.Lines)
            .Must(lines => lines.Count is >= 1 and <= WarehouseTask.MaxLines)
            .When(command => command.HandlingUnitId is null)
            .WithMessage($"A task has between 1 and {WarehouseTask.MaxLines} lines, or a handling unit.");
        RuleFor(command => command.Lines)
            .Must(lines => lines.Count == 0)
            .When(command => command.HandlingUnitId is not null)
            .WithMessage("Send the lines or the handling unit, not both.");
        RuleFor(command => command.HandlingUnitId)
            .Null()
            .When(command => command.Lines.Count > 0)
            .WithMessage("Send the lines or the handling unit, not both.");
        RuleFor(command => command.HandlingUnitId)
            .NotNull()
            .When(command => command.Lines.Count == 0)
            .WithMessage("Send the lines or the handling unit.");
        RuleFor(command => command.HandlingUnitId)
            .NotEqual(Guid.Empty)
            .When(command => command.HandlingUnitId is not null);
        RuleForEach(command => command.Lines).NotNull();
        RuleForEach(command => command.Lines).ChildRules(line =>
            line.RuleFor(item => item.Quantity).GreaterThan(0m).LessThan(QuantityLimit));
    }
}

/// <summary>
/// El rescate de un almacenamiento dirigido (spec T4 §6 y D-8): si un supervisor cancela una tarea <c>Putaway</c>, lo recibido queda
/// <c>Received</c> en el muelle sin tarea, y un <c>Move</c> manual conservaría el estado (quedaría <c>Received</c> en el bin y nunca
/// disponible). Esto crea <b>una</b> tarea <c>Putaway</c> con las líneas pedidas, desde el muelle de la bodega, publicada y sin destino
/// (el servidor lo sugiere al reclamar). Permiso <c>wms.task.manage</c>; ruta IK. No valida existencias (DA-26): las valida el ledger al
/// confirmar. <b>No depende de <c>receiving_enabled</c></b>: es del supervisor y no una escritura de recepción. Una bodega ajena o
/// inexistente es 403, nunca 404 (CLAUDE.md).
/// <para>T4b §5.7 (D-6): con <c>HandlingUnitId</c> numera (<c>task-seq</c>) y <b>después</b> bloquea la placa (el orden de §5.2). Una placa que no
/// existe en el tenant es 403; de otra bodega o de otro dueño, 422 <c>wms.handling_unit.invalid</c>; no lista (puntos 1 a 4, y <c>Active</c>),
/// 422 <c>wms.task.handling_unit_not_ready</c>; con un <c>Putaway</c> de placa abierto, 422 <c>wms.task.handling_unit_has_open_task</c> con
/// <c>taskId</c>. Crea una tarea con la línea de placa y el dueño de la placa.</para>
/// </summary>
public sealed class CreatePutawayTaskHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWmsProvisioner provisioner,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IOwnerRepository owners,
    IWarehouseRepository warehouses,
    ILotRepository lots,
    IVariantProfileRepository profiles,
    IWarehouseTaskRepository tasks,
    IHandlingUnitRepository units,
    IIncidentRepository incidents,
    WarehouseTaskDtoComposer composer,
    WmsNumberingDay numberingDay,
    IValidator<CreatePutawayTaskCommand> validator)
    : ICommandHandler<CreatePutawayTaskCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(CreatePutawayTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.TaskManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var creator = await caller.RequireAsync(command.TenantId, cancellationToken);

        // S5: el Self lo escribe sólo el provisioner, que abre su propia transacción sobre el mismo contexto: va antes de la de aquí.
        if (command.OwnerId is null && command.HandlingUnitId is null)
        {
            await provisioner.EnsureAsync(command.TenantId, cancellationToken);
        }

        await EnsureProfilesAsync(command, cancellationToken);

        // La numeración toma un lock de transacción, y el await using deshace todo si guardar lanza OperationReplayedException.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Doble capa: la ruta ya exigió el permiso; una bodega que no es del tenant (o no existe) es 403 y no 404, que confirmaría el id.
        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var task = command.HandlingUnitId is { } unitId
            ? await CreateForHandlingUnitAsync(command, unitId, warehouse, creator, cancellationToken)
            : await CreateForLinesAsync(command, warehouse, creator, cancellationToken);

        var data = new Dictionary<string, string?>
        {
            ["ownerId"] = task.OwnerId.Value.ToString(),
            ["number"] = task.Number,
            ["type"] = nameof(WarehouseTaskType.Putaway),
            ["lineCount"] = task.Lines.Count.ToString(CultureInfo.InvariantCulture),
        };
        if (command.HandlingUnitId is { } rescued)
        {
            data["handlingUnitId"] = rescued.ToString();
        }

        auditRecorder.Record(
            command.TenantId, executionContext.SubjectId, WmsActorType.Human, TaskCreated, Resources.Task, task.Id.ToString(), data, task.CreatedAt);

        // La tarea y los perfiles por defecto tienen que estar en la base para que el composer los lea.
        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(task, viewerMemberId: null, withEvents: false, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    private async Task<WarehouseTask> CreateForHandlingUnitAsync(
        CreatePutawayTaskCommand command, Guid unitId, Warehouse warehouse, Guid creator, CancellationToken cancellationToken)
    {
        // Numerar (task-seq) antes de bloquear la placa: el orden de §5.2, y el punto 5 se mira con task-seq tomado.
        var now = clock.UtcNow;
        var number = await tasks.NextNumberAsync(command.TenantId, await numberingDay.OfAsync(command.TenantId, now, cancellationToken), cancellationToken);
        if (!await units.LockAsync(command.TenantId, unitId, cancellationToken)
            || await units.GetAsync(command.TenantId, unitId, cancellationToken) is not { } unit)
        {
            throw WmsAuthorization.Denied();
        }

        // El alcance de la placa (su dueño y su bodega) va antes de compararla con lo pedido: quien no la alcanza recibe el mismo 403 que con una
        // placa inexistente, y el 422 de abajo no le confirma que existe.
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.TaskManage, unit.OwnerId, unit.WarehouseId, cancellationToken);
        if (unit.WarehouseId != command.WarehouseId || (command.OwnerId is { } requested && requested != unit.OwnerId))
        {
            throw new WmsDomainException(WmsErrorCodes.HandlingUnitInvalid, "La placa no es de esta bodega o de este dueño.");
        }
        var dock = warehouse.ReceivingDockId
            ?? throw new WmsDomainException(
                WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de crear la tarea.");

        // Una placa Building sigue en una recepción que cuenta: no se rescata hasta que se selle.
        var contents = await units.ListContentsByStatusAsync(command.TenantId, [unitId], cancellationToken);
        var open = await incidents.ListOpenReceivingIdsByHandlingUnitAsync(command.TenantId, [unitId], cancellationToken);
        if (unit.Status != HandlingUnitStatus.Active
            || !HandlingUnitPutawayReadiness.IsReady(
                unit.Status,
                unit.CurrentLocationId,
                dock.Value,
                contents.Select(content => (content.Status, content.Quantity)),
                open.GetValueOrDefault(unitId, []).Count))
        {
            throw HandlingUnitPutawayReadiness.NotReady();
        }

        if ((await tasks.FindOpenHandlingUnitPutawaysAsync(command.TenantId, [unitId], cancellationToken)).TryGetValue(unitId, out var openTask))
        {
            throw new HandlingUnitHasOpenTaskException(openTask.TaskId);
        }

        var task = WarehouseTask.CreatePutaway(
            command.TenantId,
            number,
            warehouse.Id,
            new OwnerId(unit.OwnerId),
            [WarehouseTaskLine.CreateHandlingUnitPutaway(unitId, dock)],
            TaskSourceType.Manual,
            null,
            now,
            creator,
            command.Note);
        tasks.Add(task);
        return task;
    }

    private async Task<WarehouseTask> CreateForLinesAsync(
        CreatePutawayTaskCommand command, Warehouse warehouse, Guid creator, CancellationToken cancellationToken)
    {
        var ownerId = await ResolveOwnerAsync(command, cancellationToken);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.TaskManage, ownerId, command.WarehouseId, cancellationToken);

        var dock = warehouse.ReceivingDockId
            ?? throw new WmsDomainException(
                WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de crear la tarea.");

        await TaskLotRules.EnsureLotsAsync(
            lots,
            command.TenantId,
            ownerId,
            [.. command.Lines.Where(line => line.LotId is not null).Select(line => (line.VariantId, line.LotId!.Value))],
            cancellationToken);

        var now = clock.UtcNow;
        var number = await tasks.NextNumberAsync(command.TenantId, await numberingDay.OfAsync(command.TenantId, now, cancellationToken), cancellationToken);
        var task = WarehouseTask.CreatePutaway(
            command.TenantId,
            number,
            warehouse.Id,
            new OwnerId(ownerId),
            [.. command.Lines.Select(line => WarehouseTaskLine.CreatePutaway(
                line.VariantId, line.LotId is { } lot ? new LotId(lot) : null, dock, line.Quantity))],
            TaskSourceType.Manual,
            null,
            now,
            creator,
            command.Note);
        tasks.Add(task);
        return task;
    }

    // P-8: el perfil por defecto nace al primer acceso. De paso frena la variante que Catalog no conoce y la cantidad con más
    // decimales de los que la variante admite, que dejarían una tarea imposible de confirmar.
    private async Task EnsureProfilesAsync(CreatePutawayTaskCommand command, CancellationToken cancellationToken)
    {
        foreach (var group in command.Lines.GroupBy(line => line.VariantId))
        {
            var profile = await profiles.GetOrCreateDefaultAsync(command.TenantId, group.Key, cancellationToken);
            if (group.Any(line => decimal.Round(line.Quantity, profile.BaseUomPrecision) != line.Quantity))
            {
                throw new WmsDomainException(
                    WmsErrorCodes.UomPrecisionExceeded,
                    $"La cantidad admite como máximo {profile.BaseUomPrecision} decimales para esta variante.");
            }
        }
    }

    private async Task<Guid> ResolveOwnerAsync(CreatePutawayTaskCommand command, CancellationToken cancellationToken)
    {
        if (command.OwnerId is not { } requested)
        {
            return (await owners.GetSelfAsync(command.TenantId, cancellationToken)).Id.Value;
        }

        var owner = await owners.FindAsync(command.TenantId, new OwnerId(requested), cancellationToken)
            ?? throw WmsNotFound.Owner(requested);
        return owner.Id.Value;
    }
}
