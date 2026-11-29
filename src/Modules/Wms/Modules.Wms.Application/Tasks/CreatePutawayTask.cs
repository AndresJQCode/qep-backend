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

/// <summary>Aplanado (S25). <c>OwnerId</c> nulo es «el Self del tenant». <c>Lines</c> nunca llega nulo.</summary>
public sealed record CreatePutawayTaskCommand(
    Guid TenantId,
    Guid WarehouseId,
    Guid? OwnerId,
    string? Note,
    IReadOnlyList<PutawayTaskLineRequest> Lines) : ICommand<TaskDto>
{
    public static CreatePutawayTaskCommand From(Guid tenantId, CreatePutawayTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, request.WarehouseId, request.OwnerId, request.Note, request.Lines ?? []);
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
        RuleFor(command => command.Lines)
            .Must(lines => lines.Count is >= 1 and <= WarehouseTask.MaxLines)
            .WithMessage($"A task has between 1 and {WarehouseTask.MaxLines} lines.");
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
        if (command.OwnerId is null)
        {
            await provisioner.EnsureAsync(command.TenantId, cancellationToken);
        }

        await EnsureProfilesAsync(command, cancellationToken);

        // La numeración toma un lock de transacción, y el await using deshace todo si guardar lanza OperationReplayedException.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Doble capa: la ruta ya exigió el permiso; una bodega que no es del tenant (o no existe) es 403 y no 404, que confirmaría el id.
        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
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

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            TaskCreated,
            Resources.Task,
            task.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["ownerId"] = ownerId.ToString(),
                ["number"] = task.Number,
                ["type"] = nameof(WarehouseTaskType.Putaway),
                ["lineCount"] = task.Lines.Count.ToString(CultureInfo.InvariantCulture),
            },
            now);

        // La tarea y los perfiles por defecto tienen que estar en la base para que el composer los lea.
        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(task, viewerMemberId: null, withEvents: false, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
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
