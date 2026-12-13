using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using QuotationsClaimedMessage = BuildingBlocks.Infrastructure.Messaging.ClaimedMessage<
    Modules.Quotations.Infrastructure.Persistence.QuotationsDbContext,
    Modules.Quotations.Infrastructure.Persistence.QuotationsOutboxMessage>;
using QuotationsClaimedOutboxConsumer = BuildingBlocks.Infrastructure.Messaging.ClaimedOutboxConsumer<
    Modules.Quotations.Infrastructure.Persistence.QuotationsDbContext,
    Modules.Quotations.Infrastructure.Persistence.QuotationsInboxMessage,
    Modules.Quotations.Infrastructure.Persistence.QuotationsOutboxMessage>;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// Spec WMS T7 §5.6 (D-25): consume del outbox de plataforma <c>wms.outbound.packed.v1</c> y delega en <see cref="WmsOrderPackedApplier"/>. El
/// lote y el reclamo son del <c>ClaimedOutboxConsumer</c> de BuildingBlocks en modo <see cref="ClaimMode.FixedLease"/> (reclamo de 2 minutos
/// mientras procesa, la curva tras una falla, marca condicional): el efecto (pedido, eventos de salida, historia y auditoría) y el inbox se
/// confirman en la misma transacción. Un payload malformado se marca procesado sin efecto, se registra y cuenta como falla. Cada intento fallido suma
/// <c>qep.quotations.wms_packed.failures</c>: el mensaje se reintenta siempre (5 s, 30 s, 5 min), nunca se descarta. Singleton.
/// <para>Empresa en eliminación: el evento de una empresa con su eliminación pedida (<see cref="ITenantDeletionState"/>, sin caché)
/// se marca procesado sin efecto, como un payload malformado pero sin contar como falla.</para>
/// </summary>
internal sealed partial class QuotationsWmsEventsProcessor(
    IServiceScopeFactory scopeFactory, QuotationsMetrics metrics, ILogger<QuotationsWmsEventsProcessor> logger)
{
    internal const string Consumer = "quotations.wms-events";
    internal const string PackedEvent = "wms.outbound.packed.v1";

    /// <summary>Desde qué intento una falla se loguea en Error: el primero que deja la espera de 5 minutos por delante.</summary>
    internal const int ErrorAfterAttempts = 3;

    private static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private readonly QuotationsClaimedOutboxConsumer claims = new(
        scopeFactory, new ClaimedOutboxOptions(Consumer, [PackedEvent], RetryDelays, ClaimMode.FixedLease));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) belongs to tenant {TenantId}, which is being deleted; it is marked as processed without effect.")]
    private static partial void LogTenantDeleted(ILogger logger, Guid messageId, string eventName, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotations could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotations failed to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its claim expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotations keeps failing to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; the order stays not prepared although the warehouse packed it. It is retried when its claim expires.")]
    private static partial void LogAttemptFailedRepeatedly(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbound order {OutboundOrderId} was packed for order {OrderId} of tenant {TenantId}, but the order does not exist; ignored.")]
    private static partial void LogOrderNotFound(ILogger logger, Guid tenantId, Guid orderId, Guid outboundOrderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbound order {OutboundOrderId} was packed for order {OrderId} of tenant {TenantId}, but the order is not open and unprepared; left as it is.")]
    private static partial void LogLeftAlone(ILogger logger, Guid tenantId, Guid orderId, Guid outboundOrderId);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        claims.ProcessBatchAsync(ProcessAsync, LogFailure, cancellationToken);

    private async Task ProcessAsync(QuotationsClaimedMessage message, CancellationToken cancellationToken)
    {
        var unitOfWork = message.Services.GetRequiredService<IQuotationsUnitOfWork>();
        var applier = message.Services.GetRequiredService<WmsOrderPackedApplier>();
        var record = message.Record;

        // El reclamo ya se commiteó solo; desde acá todo va en una transacción. Sin Commit, el Dispose la deshace.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (record.EventName == PackedEvent && WmsEventPayloads.TryReadPacked(record.PayloadJson, out var packed))
        {
            // Regla de eliminación de empresa: el purgador pudo correr ya, y escribir ahora (pedido, historia, evento de salida)
            // dejaría filas en una empresa que nadie podría borrar. Procesado sin efecto y sin contar como falla: reintentarlo
            // no cambia nada.
            if (await message.Services.GetRequiredService<ITenantDeletionState>()
                    .IsDeletionRequestedAsync(packed.TenantId, cancellationToken))
            {
                LogTenantDeleted(logger, record.Id, record.EventName, packed.TenantId);
                await claims.MarkProcessedAsync(message, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }

            var outcome = await applier.ApplyAsync(packed, message.Now, cancellationToken);
            if (outcome == WmsOrderPackedOutcome.OrderNotFound)
            {
                LogOrderNotFound(logger, packed.TenantId, packed.OrderId, packed.OutboundOrderId);
            }
            else if (outcome == WmsOrderPackedOutcome.LeftAlone)
            {
                // D-15: la consola ya lo preparó, o lo anularon o archivaron; nunca se deshace nada.
                LogLeftAlone(logger, packed.TenantId, packed.OrderId, packed.OutboundOrderId);
            }
        }
        else
        {
            // Reintentarlo no lo arregla, así que se marca procesado; pero alguien tiene que verlo: cuenta como falla.
            metrics.RecordWmsPackedFailure();
            LogMalformed(logger, record.Id, record.EventName);
        }

        await claims.MarkProcessedAsync(message, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Sin intento (null) falló el reclamo mismo: no se contó nada y el mensaje vuelve en el tick siguiente.
    private void LogFailure(Exception exception, QuotationsOutboxMessage record, int? attempts)
    {
        if (attempts is not { } attempt)
        {
            LogClaimFailed(logger, exception, record.Id);
            return;
        }

        metrics.RecordWmsPackedFailure();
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
