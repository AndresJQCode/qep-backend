using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Persistence;
using PurchasesClaimedMessage = BuildingBlocks.Infrastructure.Messaging.ClaimedMessage<
    Modules.Purchases.Infrastructure.Persistence.PurchasesDbContext,
    Modules.Purchases.Infrastructure.Persistence.PurchasesOutboxRecord>;
using PurchasesClaimedOutboxConsumer = BuildingBlocks.Infrastructure.Messaging.ClaimedOutboxConsumer<
    Modules.Purchases.Infrastructure.Persistence.PurchasesDbContext,
    Modules.Purchases.Infrastructure.Persistence.PurchasesInboxMessage,
    Modules.Purchases.Infrastructure.Persistence.PurchasesOutboxRecord>;

namespace Modules.Purchases.Infrastructure.Messaging;

/// <summary>
/// WMS T3a (spec §5.5): consume del outbox de plataforma <c>wms.inbound.closed.v1</c> y delega en <see cref="WmsInboundClosedApplier"/>.
/// Copia de <c>WholesaleOrderEventsProcessor</c> sin <c>RetryLater</c>: el efecto (orden, evento de salida, auditoría) y el inbox se
/// confirman en la misma transacción, así que un mensaje procesado nunca queda sin marcar ni uno marcado sin su efecto. Un payload
/// malformado se marca procesado sin efecto y se registra. Cada intento fallido suma
/// <c>qep.purchases.inbound_closed.failures</c>: el mensaje se reintenta siempre (curva 5 s, 30 s, 5 min), nunca se descarta.
/// Singleton: el estado es del proceso.
/// </summary>
internal sealed partial class WmsInboundEventsProcessor(
    IServiceScopeFactory scopeFactory, PurchasesMetrics metrics, ILogger<WmsInboundEventsProcessor> logger)
{
    internal const string Consumer = "purchases.wms-inbound-events";
    internal const string ClosedEvent = "wms.inbound.closed.v1";

    /// <summary>Desde qué intento una falla se loguea en Error: el primero que deja la espera de 5 minutos por delante.</summary>
    internal const int ErrorAfterAttempts = 3;

    private static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    internal PurchasesClaimedOutboxConsumer Claims { get; } =
        new(scopeFactory, new ClaimedOutboxOptions(Consumer, [ClosedEvent], RetryDelays, ClaimMode.FixedLease));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Purchases could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Purchases failed to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its claim expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Purchases keeps failing to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; the purchase order stays Confirmed although its inbound document is closed. It is retried when its claim expires.")]
    private static partial void LogAttemptFailedRepeatedly(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        Claims.ProcessBatchAsync(ProcessAsync, LogFailure, cancellationToken);

    internal async Task ProcessAsync(PurchasesClaimedMessage message, CancellationToken cancellationToken)
    {
        var unitOfWork = message.Services.GetRequiredService<IPurchasesUnitOfWork>();
        var applier = message.Services.GetRequiredService<WmsInboundClosedApplier>();
        var record = message.Record;

        // El reclamo ya se commiteó solo; desde acá todo va en una transacción. Sin Commit, el Dispose la deshace.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (record.EventName == ClosedEvent && WmsInboundEventPayloads.TryReadClosed(record.PayloadJson, out var closed))
        {
            await applier.ApplyAsync(closed, message.Now, cancellationToken);
        }
        else
        {
            // Reintentarlo no lo arregla, así que se marca procesado; pero alguien tiene que verlo: cuenta como falla.
            metrics.RecordInboundClosedFailure();
            LogMalformed(logger, record.Id, record.EventName);
        }

        await Claims.MarkProcessedAsync(message, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Sin intento (null) falló el reclamo mismo: no se contó nada y el mensaje vuelve en el tick siguiente.
    internal void LogFailure(Exception exception, PurchasesOutboxRecord record, int? attempts)
    {
        if (attempts is not { } attempt)
        {
            LogClaimFailed(logger, exception, record.Id);
            return;
        }

        metrics.RecordInboundClosedFailure();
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
