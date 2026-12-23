using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Pipeline.Application;
using Modules.Pipeline.Infrastructure.Persistence;
using PipelineClaimedMessage = BuildingBlocks.Infrastructure.Messaging.ClaimedMessage<
    Modules.Pipeline.Infrastructure.Persistence.PipelineDbContext,
    Modules.Pipeline.Infrastructure.Persistence.PipelineOutboxRecord>;
using PipelineClaimedOutboxConsumer = BuildingBlocks.Infrastructure.Messaging.ClaimedOutboxConsumer<
    Modules.Pipeline.Infrastructure.Persistence.PipelineDbContext,
    Modules.Pipeline.Infrastructure.Persistence.PipelineInboxMessage,
    Modules.Pipeline.Infrastructure.Persistence.PipelineOutboxRecord>;

namespace Modules.Pipeline.Infrastructure.Messaging;

/// <summary>
/// Spec 2026-10-13 D6: consume del outbox de plataforma los eventos del ciclo de una cotización y de un pedido (spec 2026-10-15
/// §7: <c>order.created</c>; spec 2026-12-15 de aprobación: <c>project-quotation.approved</c>) y delega en
/// <see cref="QuotationEventApplier"/>. El efecto (negocio, foto, historial y auditoría) y la marca del inbox se confirman en la
/// misma transacción: un mensaje procesado nunca queda sin marcar, ni uno marcado sin su efecto. Singleton: el estado es del proceso.
/// La curva es la de <c>SessionRevocationWorker</c> (5 s, 30 s, 5 minutos): la falla más probable es una carrera de versión con
/// una edición del asesor, que se resuelve en el reintento.
/// </summary>
internal sealed partial class QuotationEventsProcessor(IServiceScopeFactory scopeFactory, ILogger<QuotationEventsProcessor> logger)
{
    internal const string Consumer = "pipeline.quotation-events";
    internal const string SentEvent = "quotations.quotation.sent.v1";
    internal const string ConvertedEvent = "quotations.quotation.converted.v1";

    /// <summary>Tarjeta 604: se eliminó una cotización (borrado lógico); Pipeline quita su vínculo con el negocio.</summary>
    internal const string DeletedEvent = "quotations.quotation.deleted.v1";

    /// <summary>Spec 2026-12-15 de aprobación: el líder registró que el cliente aprobó una cotización de proyecto. Mismo payload que
    /// <see cref="SentEvent"/>, así que el lector no cambia; gana el negocio sin pedido.</summary>
    internal const string ApprovedEvent = "quotations.project-quotation.approved.v1";
    internal const string OrderCreatedEvent = "quotations.order.created.v1";
    internal const string OrderCancelledEvent = "quotations.order.cancelled.v1";

    /// <summary>Tarjeta 606: se eliminó un pedido (borrado lógico); Pipeline lo suelta del negocio.</summary>
    internal const string OrderDeletedEvent = "quotations.order.deleted.v1";

    /// <summary>Desde qué intento una falla se loguea en Error: el primero que deja la espera de 5 minutos por delante.</summary>
    internal const int ErrorAfterAttempts = 3;

    private static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private readonly PipelineClaimedOutboxConsumer claims = new(
        scopeFactory,
        new ClaimedOutboxOptions(Consumer, [SentEvent, ConvertedEvent, ApprovedEvent, OrderCreatedEvent, OrderCancelledEvent, DeletedEvent, OrderDeletedEvent], RetryDelays));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pipeline could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pipeline failed to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its claim expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Pipeline keeps failing to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its claim expires.")]
    private static partial void LogAttemptFailedRepeatedly(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        claims.ProcessBatchAsync(ProcessAsync, LogFailure, cancellationToken);

    private async Task ProcessAsync(PipelineClaimedMessage message, CancellationToken cancellationToken)
    {
        var applier = message.Services.GetRequiredService<QuotationEventApplier>();
        var record = message.Record;
        var readable = true;

        // El reclamo ya se commiteó solo; desde acá todo va en una transacción. Sin Commit, el Dispose la deshace.
        await using var transaction = await message.DbContext.Database.BeginTransactionAsync(cancellationToken);
        switch (record.EventName)
        {
            case OrderCreatedEvent when QuotationEventPayloads.TryReadOrderCreated(record.PayloadJson, out var created):
                await applier.ApplyOrderCreatedAsync(created, message.Now, cancellationToken);
                break;
            case OrderCancelledEvent when QuotationEventPayloads.TryReadOrderCancelled(record.PayloadJson, out var cancelled):
                await applier.ApplyOrderCancelledAsync(cancelled, message.Now, cancellationToken);
                break;
            case OrderDeletedEvent when QuotationEventPayloads.TryReadOrderDeleted(record.PayloadJson, out var deletedOrder):
                await applier.ApplyOrderDeletedAsync(deletedOrder, message.Now, cancellationToken);
                break;
            case DeletedEvent when QuotationEventPayloads.TryReadQuotationDeleted(record.PayloadJson, out var deleted):
                await applier.ApplyDeletedAsync(deleted, message.Now, cancellationToken);
                break;
            case SentEvent when QuotationEventPayloads.TryReadQuotation(record.PayloadJson, out var sent):
                await applier.ApplySentAsync(sent, message.Now, cancellationToken);
                break;
            case ConvertedEvent when QuotationEventPayloads.TryReadQuotation(record.PayloadJson, out var converted):
                await applier.ApplyConvertedAsync(converted, message.Now, cancellationToken);
                break;
            case ApprovedEvent when QuotationEventPayloads.TryReadQuotation(record.PayloadJson, out var approved):
                await applier.ApplyApprovedAsync(approved, message.Now, cancellationToken);
                break;
            default:
                readable = false;
                break;
        }

        if (!readable)
        {
            LogMalformed(logger, record.Id, record.EventName);
        }

        await claims.MarkProcessedAsync(message, cancellationToken);
        await message.Services.GetRequiredService<IPipelineUnitOfWork>().SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Sin intento (null) falló el reclamo mismo: no se contó nada y el mensaje vuelve en el tick siguiente.
    private void LogFailure(Exception exception, PipelineOutboxRecord record, int? attempts)
    {
        if (attempts is not { } attempt)
        {
            LogClaimFailed(logger, exception, record.Id);
            return;
        }

        if (attempt >= ErrorAfterAttempts)
        {
            LogAttemptFailedRepeatedly(logger, exception, record.Id, record.EventName, attempt);
        }
        else
        {
            LogAttemptFailed(logger, exception, record.Id, record.EventName, attempt);
        }
    }
}
