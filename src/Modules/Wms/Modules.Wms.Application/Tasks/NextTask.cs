using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

public sealed record NextTaskCommand(Guid TenantId, Guid WarehouseId, string DeviceId) : ICommand<NextTaskResultDto>
{
    public static NextTaskCommand From(Guid tenantId, NextTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.WarehouseId, request.DeviceId ?? string.Empty);
    }
}

public sealed class NextTaskValidator : AbstractValidator<NextTaskCommand>
{
    public NextTaskValidator() => RuleFor(command => command.DeviceId).MustBeADeviceId();
}

/// <summary>«Siguiente tarea» (spec 2026-11-26 §6.8): la mejor elegible, ya reclamada. Repetirla devuelve la que tiene en curso, con
/// el lease renovado.
/// <para>Spec 2026-11-30 §5.1 y §7.6 (R2): del pool sólo ofrece los tipos en modo <c>Free</c> (sin fila, todos lo son: el comportamiento de
/// antes); de los tipos en <c>Manual</c> y <c>Automatic</c> sólo lo ya asignado a quien pide, incluida la oferta del motor (R4): reclamarla la
/// acepta. Como el motor toma el mismo candado del operario antes que la tarea, los dos nunca le dan la misma tarea a dos personas. Mismo
/// contrato: lo asignado o 204.</para>
/// <para>D-8 (R5): con <see cref="WmsAvailabilityOptions.NextRequiresAvailable"/> prendido exige estar <c>Available</c> (422
/// <c>wms.availability.not_available</c>); apagado por defecto hasta desplegar Android 1/5.</para>
/// </summary>
public sealed class NextTaskHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IWarehouseTaskRepository tasks,
    ITaskAssignmentModeRepository assignmentModes,
    IClock clock,
    WarehouseTaskDtoComposer composer,
    TaskClaimedNotifier claimedNotifier,
    IValidator<NextTaskCommand> validator,
    IOperatorAvailabilityRepository availability,
    WmsAvailabilityOptions availabilityOptions)
    : ICommandHandler<NextTaskCommand, NextTaskResultDto>
{
    public async Task<NextTaskResultDto> HandleAsync(NextTaskCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.DocumentRead, warehouseId: command.WarehouseId, ct: cancellationToken);
        // Una bodega que no es del tenant (o no existe) es 403 antes que cualquier otra cosa: sin esto, un operario con una tarea en curso
        // en otra bodega recibía TaskMemberBusy con el id de su tarea aunque el warehouseId no existiera.
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var types = TaskTypePermissions.AllowedFor(executionContext);
        if (types.Count == 0)
        {
            throw WmsAuthorization.Denied();
        }

        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(TaskMemberLocks.For(member), cancellationToken);

        // D-8 (R5): bajo el candado del operario, el mismo con el que cambia su estado. Antes que todo, también antes de retomar la tarea en
        // curso: quien pausó vuelve con «Disponible» y después pide.
        if (availabilityOptions.NextRequiresAvailable
            && (await availability.FindAsync(command.TenantId, member, cancellationToken))?.State != OperatorAvailabilityState.Available)
        {
            throw new WmsDomainException(
                WmsErrorCodes.AvailabilityNotAvailable,
                "Para pedir una tarea primero tienes que estar disponible.");
        }

        var current = await tasks.FindInProgressOfMemberAsync(command.TenantId, member, cancellationToken);
        if (current is not null)
        {
            if (current.WarehouseId.Value != command.WarehouseId)
            {
                throw new TaskMemberBusyException(current.Id);
            }

            // M2: la fila se bloquea y se recarga antes de renovar (orden: operario → tarea). Si el barrido la venció en el medio y
            // sigue siendo suya (reclamo y token intactos, y es de las que su rol puede hacer), se la vuelve a reclamar: en el mismo
            // celular conserva el token (DA-34). Si ya no es suya (un supervisor la retuvo o la reasignó), sigue el camino normal.
            if (await tasks.LockAsync(command.TenantId, current.Id, cancellationToken)
                && await tasks.GetAsync(command.TenantId, current.Id, cancellationToken) is { } mine
                && mine.ClaimedByMemberId == member
                && types.Contains(mine.Type))
            {
                var swept = mine.Status == WarehouseTaskStatus.Ready
                    || (mine.Status == WarehouseTaskStatus.Assigned && mine.AssignedMemberId == member);
                if (mine.Status == WarehouseTaskStatus.InProgress)
                {
                    mine.RenewClaim(member, command.DeviceId, clock.UtcNow);
                }
                else if (swept && mine.LeaseToken is not null)
                {
                    var resumedAt = clock.UtcNow;
                    mine.Claim(member, command.DeviceId, resumedAt);
                    await claimedNotifier.NotifyAsync(new TaskClaimed(mine, member, resumedAt), cancellationToken);
                }

                if (mine.Status == WarehouseTaskStatus.InProgress)
                {
                    var own = await composer.ComposeAsync(mine, member, withEvents: false, cancellationToken);
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    return new NextTaskResultDto(own);
                }
            }
        }

        var now = clock.UtcNow;
        // T6 §5.3 (D-6) y V-2 (c): con mercancía en la mano (reclamante de una NeedsRecovery) se retoma esa antes de buscar candidata, desde
        // esta bodega; en otra, o si su rol ya no hace ese tipo, 409 con su id: no recibe trabajo nuevo con el carro lleno. Orden: operario →
        // tarea (LockAsync antes de GetAsync).
        if (await tasks.FindNeedsRecoveryOfMemberAsync(command.TenantId, member, cancellationToken) is { } holding)
        {
            if (holding.WarehouseId.Value != command.WarehouseId || !types.Contains(holding.Type))
            {
                throw new TaskMemberBusyException(holding.Id);
            }

            if (await tasks.LockAsync(command.TenantId, holding.Id, cancellationToken)
                && await tasks.GetAsync(command.TenantId, holding.Id, cancellationToken) is { Status: WarehouseTaskStatus.NeedsRecovery } recovering
                && recovering.ClaimedByMemberId == member)
            {
                recovering.Claim(member, command.DeviceId, now);
                await claimedNotifier.NotifyAsync(new TaskClaimed(recovering, member, now), cancellationToken);
                var resumed = await composer.ComposeAsync(recovering, member, withEvents: false, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return new NextTaskResultDto(resumed);
            }
        }

        var split = AssignmentModePolicy.SplitForNext(types, await assignmentModes.FindAsync(command.TenantId, cancellationToken));
        var candidate = await tasks.LockNextCandidateAsync(
            command.TenantId, command.WarehouseId, member, split.Pool, split.AssignedOnly, now, cancellationToken);
        if (candidate is not { } candidateId)
        {
            return new NextTaskResultDto(null);
        }

        // La fila ya está bloqueada por esta transacción (FOR UPDATE SKIP LOCKED).
        var task = await tasks.GetAsync(command.TenantId, candidateId, cancellationToken)
            ?? throw WmsNotFound.Task(candidateId);
        task.Claim(member, command.DeviceId, now);
        await claimedNotifier.NotifyAsync(new TaskClaimed(task, member, now), cancellationToken);
        var dto = await composer.ComposeAsync(task, member, withEvents: false, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new NextTaskResultDto(dto);
    }
}
