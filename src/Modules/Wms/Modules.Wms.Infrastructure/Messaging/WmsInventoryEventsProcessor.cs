using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Tenancy.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.Infrastructure.Messaging;

/// <summary>
/// Inventario básico (spec §5.2): consume del outbox de plataforma los doce eventos (los once de §5.1 y <c>order.deleted</c>) y delega cada uno en
/// <see cref="IInventoryEventApplier"/>. Por mensaje abre la transacción de la unidad de trabajo del <see cref="WmsDbContext"/>: el
/// efecto (reservas, asientos del ledger, fila de estado) y el inbox se confirman juntos, y un mensaje procesado nunca queda sin
/// marcar ni uno marcado sin su efecto.
/// <para>Payload malformado: procesado sin efecto y registrado, como Pipeline. Falla: se reintenta con <see cref="InventoryRetryCurve"/>
/// (5 s, 30 s, 5 min... hasta 8 h) y en el intento <see cref="InventoryRetryCurve.MaxAttempts"/> el mensaje se <b>detiene</b>: deja de
/// reclamarse, se registra en Error y sólo frena a su documento (la puerta por documento sigue contándolo como pendiente, así que
/// nunca pasa uno posterior en desorden). Singleton: el estado es del proceso.</para>
/// <para>Empresa en eliminación (spec 2026-12-10 §2.6): el evento de una empresa con su eliminación pedida
/// (<see cref="ITenantDeletionState"/>, sin caché) se marca procesado sin efecto, como un payload malformado.</para>
/// </summary>
internal sealed partial class WmsInventoryEventsProcessor(
    IServiceScopeFactory scopeFactory,
    IOptions<WmsInventoryEventsOptions> options,
    WmsMetrics metrics,
    ILogger<WmsInventoryEventsProcessor> logger)
{
    internal const string Consumer = "wms.inventory-events";

    internal ClaimedOutboxConsumer Claims { get; } =
        new(scopeFactory, Consumer, InventoryEventPayloads.EventNames, InventoryRetryCurve.Delays);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) belongs to tenant {TenantId}, which is being deleted; it is marked as processed without effect.")]
    private static partial void LogTenantDeleted(ILogger logger, Guid messageId, string eventName, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms failed to apply inventory event {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its wait expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Wms stopped inventory event {MessageId} ({EventName}) after {Attempt} failed attempts; its document waits until someone retries or discards it.")]
    private static partial void LogEventStopped(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Wms could not record the stop of inventory event {MessageId}; its claim expires and the stop is tried again.")]
    private static partial void LogStopFailed(ILogger logger, Exception exception, Guid messageId);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        Claims.ProcessBatchAsync(options.Value.StartAt, ProcessAsync, OnFailureAsync, cancellationToken);

    internal async Task ProcessAsync(ClaimedMessage message, CancellationToken cancellationToken)
    {
        var unitOfWork = message.Services.GetRequiredService<IWmsUnitOfWork>();
        var record = message.Record;

        // El reclamo ya se commiteó solo; desde acá todo va en una transacción. Sin Commit, el Dispose la deshace.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!InventoryEventPayloads.TryParse(record.EventName, record.PayloadJson, out var parsed))
        {
            LogMalformed(logger, record.Id, record.EventName);
        }
        else if (await message.Services.GetRequiredService<ITenantDeletionState>()
                     .IsDeletionRequestedAsync(parsed.TenantId, cancellationToken))
        {
            // Spec 2026-12-10 §2.6: el purgador de la bodega pudo correr ya, y una fila escrita ahora (reserva, asiento del ledger,
            // estado o detención) quedaría en una empresa eliminada sin que nadie la pudiera borrar. Procesado sin efecto.
            LogTenantDeleted(logger, record.Id, record.EventName, parsed.TenantId);
        }
        else
        {
            var applier = message.Services.GetRequiredService<IInventoryEventApplier>();
            await applier.ApplyAsync(
                new InventoryMessage(record.Id, record.EventName, record.PayloadJson, record.OccurredAt, message.Attempts),
                cancellationToken);
        }

        await Claims.MarkProcessedAsync(message, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    // Sin intento (null) falló el reclamo mismo: no se contó nada y el mensaje vuelve en el tick siguiente.
    private async Task OnFailureAsync(Exception exception, OutboxRow record, int? attempts, CancellationToken cancellationToken)
    {
        if (attempts is not { } attempt)
        {
            LogClaimFailed(logger, exception, record.Id);
            return;
        }

        if (!InventoryRetryCurve.ShouldStop(attempt))
        {
            LogAttemptFailed(logger, exception, record.Id, record.EventName, attempt);
            return;
        }

        LogEventStopped(logger, exception, record.Id, record.EventName, attempt);
        await StopAsync(exception, record, attempt, cancellationToken);
    }

    /// <summary>
    /// Detiene el mensaje y deja la detención en <c>wms.inventory_event_stops</c>, en una sola transacción. Su reclamo pasa a un instante que no llega (<see cref="WmsInboxClaims.StoppedUntil"/>), así que el lote
    /// ya no lo toma ni lo reclama otra réplica, y <c>processed_at</c> sigue nulo, así que la puerta por documento lo cuenta como
    /// pendiente y los eventos posteriores del documento siguen esperando. Si no se puede escribir, el reclamo corto vence y el
    /// intento siguiente (ya pasado el tope) vuelve a detenerlo.
    /// </summary>
    private async Task StopAsync(Exception exception, OutboxRow record, int attempt, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var dbContext = services.GetRequiredService<WmsDbContext>();
            var unitOfWork = services.GetRequiredService<IWmsUnitOfWork>();
            var now = services.GetRequiredService<BuildingBlocks.Application.IClock>().UtcNow;

            // El reclamo largo y el registro van juntos: sin registro el documento quedaría frenado sin que nadie lo vea.
            await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
            await WmsInboxClaims.StopAsync(dbContext, Consumer, record.Id, cancellationToken);
            var alreadyRecorded = await dbContext.InventoryEventStops.AnyAsync(
                stop => stop.MessageId == record.Id && stop.Status == InventoryEventStopStatus.Stopped, cancellationToken);
            if (!alreadyRecorded && InventoryEventPayloads.TryParse(record.EventName, record.PayloadJson, out var parsed))
            {
                var stop = InventoryEventStop.Stop(
                    Guid.CreateVersion7(),
                    parsed.TenantId,
                    parsed.DocumentType,
                    parsed.DocumentId,
                    record.Id,
                    record.EventName,
                    attempt,
                    exception.GetType().FullName ?? exception.GetType().Name,
                    exception.Message,
                    now);
                dbContext.InventoryEventStops.Add(stop);

                // Spec 2026-11-28 §2: un aviso por miembro con el permiso, en la misma transacción que la detención. Sin nadie con el
                // permiso no se publica nada y la detención igual queda en la bandeja.
                var members = await services.GetRequiredService<IWmsMemberDirectory>()
                    .ListWithPermissionAsync(parsed.TenantId, WmsPermissions.InventoryEventsManage, cancellationToken);
                var publisher = services.GetRequiredService<IWmsEventPublisher>();
                foreach (var memberId in members)
                {
                    publisher.PublishInventoryEventStopped(memberId, stop, now);
                }

                metrics.RecordDocumentStopped();
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception stopFailure) when (stopFailure is not OperationCanceledException)
        {
            LogStopFailed(logger, stopFailure, record.Id);
        }
    }
}
