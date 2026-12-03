using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record DiscardInventoryEventStopCommand(Guid TenantId, Guid StopId, string Reason) : ICommand<InventoryEventStopDiscardedDto>
{
    public static DiscardInventoryEventStopCommand From(Guid tenantId, Guid stopId, DiscardInventoryEventStopRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Un motivo ausente llega null: se vuelve vacío para que lo atrape el validador.
        return new(tenantId, stopId, request.Reason ?? string.Empty);
    }
}

/// <summary>El motivo es texto libre: el dominio ya lo valida, pero con un código; el validador da el campo (422
/// <c>validation.failed</c> con el mapa <c>errors</c>).</summary>
public sealed class DiscardInventoryEventStopValidator : AbstractValidator<DiscardInventoryEventStopCommand>
{
    public DiscardInventoryEventStopValidator()
    {
        RuleFor(command => command.Reason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= InventoryEventStop.ReasonMaxLength)
            .WithMessage($"The reason is required and has at most {InventoryEventStop.ReasonMaxLength} characters.");
    }
}

/// <summary>
/// Descarta un evento detenido (spec 2026-11-28 §3): el mensaje se marca procesado <b>sin efecto</b>, así que el inventario de ese evento
/// no se aplica y la puerta por documento deja pasar a los siguientes, que se aplican en orden. La detención queda <c>Discarded</c> con
/// motivo, quién y cuándo, y se audita. La respuesta dice qué quedó sin aplicar para que la persona haga el ajuste a mano: ninguna
/// acción salta un evento sin dejar rastro.
/// </summary>
public sealed class DiscardInventoryEventStopHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IInventoryEventStops stops,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    InventoryEventStopComposer composer,
    IValidator<DiscardInventoryEventStopCommand> validator)
    : ICommandHandler<DiscardInventoryEventStopCommand, InventoryEventStopDiscardedDto>
{
    public async Task<InventoryEventStopDiscardedDto> HandleAsync(DiscardInventoryEventStopCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.InventoryEventsManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var memberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"inventory-event-stop:{command.StopId}", cancellationToken);
        var stop = await stops.FindAsync(command.TenantId, command.StopId, cancellationToken)
            ?? throw WmsNotFound.InventoryEventStop(command.StopId);

        var now = clock.UtcNow;
        stop.MarkDiscarded(memberId, command.Reason, now);
        await stops.DiscardMessageAsync(stop.MessageId, now, cancellationToken);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            InventoryEventDiscarded,
            Resources.InventoryEventStop,
            stop.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["documentType"] = stop.DocumentType,
                ["documentId"] = stop.DocumentId.ToString(),
                ["eventName"] = stop.EventName,
                ["messageId"] = stop.MessageId.ToString(),
                ["reason"] = stop.ResolutionReason,
            },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        var detail = await composer.ComposeAsync(stop, cancellationToken);
        return new InventoryEventStopDiscardedDto(detail, InventoryEventStopComposer.NotApplied(detail));
    }
}
