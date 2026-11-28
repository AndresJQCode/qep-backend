using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record RetryInventoryEventStopCommand(Guid TenantId, Guid StopId) : ICommand<InventoryEventStopDto>;

/// <summary>
/// Reintenta un evento detenido, después de arreglar la causa (spec 2026-11-28 §3): el mensaje vuelve a cero intentos y se reclama en el
/// siguiente lote, y la detención queda <c>Retried</c> con quién y cuándo. Si vuelve a fallar diez veces, nace otra detención. El bloqueo
/// por detención serializa a dos administradores: el segundo ve la detención ya resuelta y recibe 422 <c>not_stopped</c>.
/// </summary>
public sealed class RetryInventoryEventStopHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IInventoryEventStops stops,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    InventoryEventStopComposer composer)
    : ICommandHandler<RetryInventoryEventStopCommand, InventoryEventStopDto>
{
    public async Task<InventoryEventStopDto> HandleAsync(RetryInventoryEventStopCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.InventoryEventsManage, ct: cancellationToken);
        var memberId = await caller.RequireAsync(command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"inventory-event-stop:{command.StopId}", cancellationToken);
        var stop = await stops.FindAsync(command.TenantId, command.StopId, cancellationToken)
            ?? throw WmsNotFound.InventoryEventStop(command.StopId);

        var now = clock.UtcNow;
        stop.MarkRetried(memberId, now);
        await stops.ReleaseMessageAsync(stop.MessageId, now, cancellationToken);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            InventoryEventRetried,
            Resources.InventoryEventStop,
            stop.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["documentType"] = stop.DocumentType,
                ["documentId"] = stop.DocumentId.ToString(),
                ["eventName"] = stop.EventName,
                ["messageId"] = stop.MessageId.ToString(),
            },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await composer.ComposeAsync(stop, cancellationToken);
    }
}
