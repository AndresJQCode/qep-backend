using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Support.Application;
using Modules.Support.Domain;
using Modules.Support.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using SupportClaimedMessage = BuildingBlocks.Infrastructure.Messaging.ClaimedMessage<
    Modules.Support.Infrastructure.Persistence.SupportDbContext,
    Modules.Support.Infrastructure.Persistence.SupportOutboxMessage>;
using SupportClaimedOutboxConsumer = BuildingBlocks.Infrastructure.Messaging.ClaimedOutboxConsumer<
    Modules.Support.Infrastructure.Persistence.SupportDbContext,
    Modules.Support.Infrastructure.Persistence.SupportInboxMessage,
    Modules.Support.Infrastructure.Persistence.SupportOutboxMessage>;

namespace Modules.Support.Infrastructure.Messaging;

/// <summary>
/// Spec 2026-12-15 (CA-2 y CA-6): consume del outbox de plataforma los tres eventos con que la cotización de proyecto mueve su tarea de
/// estimación (<see cref="SupportSubscribedEvents"/>) y delega en <see cref="SupportOriginTaskApplier"/>. El lote y el reclamo son del
/// <c>ClaimedOutboxConsumer</c> de BuildingBlocks (reclamo de 2 minutos mientras procesa, la curva tras una falla, marca condicional): el
/// cambio de estado, su traza, su auditoría, la liberación del responsable y el inbox se confirman en la misma transacción, y el aviso en
/// tiempo real sale después. Un mensaje que falla (un <c>RequestConcurrencyException</c>: alguien tocó la tarea a la vez) se reintenta
/// siempre (5 s, 30 s, 5 min), nunca se descarta. Singleton.
/// <para>Sin efecto, y procesado: un payload malformado (se registra), un <c>estimationTaskId</c> nulo (la cotización no tiene tarea de
/// estimación) y el de una empresa con su eliminación pedida (<see cref="ITenantDeletionState"/>, sin caché), que no escribe nada de la
/// empresa.</para>
/// </summary>
internal sealed partial class SupportProjectQuotationEventsProcessor(
    IServiceScopeFactory scopeFactory, ILogger<SupportProjectQuotationEventsProcessor> logger)
{
    internal const string Consumer = "support.project-quotation-events";

    /// <summary>Desde qué intento una falla se loguea en Error: el primero que deja la espera de 5 minutos por delante.</summary>
    internal const int ErrorAfterAttempts = 3;

    private static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private static readonly string[] EventNames =
    [
        SupportSubscribedEvents.EstimationStarted, SupportSubscribedEvents.ScopeSubmitted, SupportSubscribedEvents.ReturnedToEstimation,
    ];

    private readonly SupportClaimedOutboxConsumer claims = new(scopeFactory, new ClaimedOutboxOptions(Consumer, EventNames, RetryDelays));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) belongs to tenant {TenantId}, which is being deleted; it is marked as processed without effect.")]
    private static partial void LogTenantDeleted(ILogger logger, Guid messageId, string eventName, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Outbox message {MessageId} ({EventName}) is from a quotation without an estimation task; it is marked as processed without effect.")]
    private static partial void LogWithoutTask(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Support could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Support failed to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its claim expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Support keeps failing to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; the estimation task does not follow its quotation. It is retried when its claim expires.")]
    private static partial void LogAttemptFailedRepeatedly(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        claims.ProcessBatchAsync(ProcessAsync, LogFailure, cancellationToken);

    private async Task ProcessAsync(SupportClaimedMessage message, CancellationToken cancellationToken)
    {
        var unitOfWork = message.Services.GetRequiredService<ISupportUnitOfWork>();
        var record = message.Record;
        SupportTicket? changed = null;

        // El reclamo ya se commiteó solo; desde acá todo va en una transacción. Sin Commit, el Dispose la deshace.
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            if (!ProjectQuotationEventPayloads.TryRead(record.PayloadJson, out var payload) || !TryMap(record.EventName, out var @event))
            {
                LogMalformed(logger, record.Id, record.EventName);
            }
            else if (await message.Services.GetRequiredService<ITenantDeletionState>()
                         .IsDeletionRequestedAsync(payload.TenantId, cancellationToken))
            {
                // Regla de eliminación de empresa: el purgador pudo correr ya, y escribir ahora (estado, traza, auditoría, evento de
                // salida) dejaría filas en una empresa que nadie podría borrar. Procesado sin efecto y sin contar como falla.
                LogTenantDeleted(logger, record.Id, record.EventName, payload.TenantId);
            }
            else if (payload.EstimationTaskId is not { } taskId)
            {
                LogWithoutTask(logger, record.Id, record.EventName);
            }
            else
            {
                changed = await message.Services.GetRequiredService<SupportOriginTaskApplier>()
                    .ApplyAsync(@event, payload.TenantId, payload.QuotationId, taskId, payload.Version, message.Now, cancellationToken);
            }

            await claims.MarkProcessedAsync(message, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // Fuera de la transacción: el aviso lo lee la pantalla ya con el cambio confirmado.
        if (changed is not null)
        {
            await SupportTicketNotices.ChangedAsync(
                message.Services.GetRequiredService<ISupportRealtime>(), changed, formerAssigneeMemberId: null, CancellationToken.None);
        }
    }

    private static bool TryMap(string eventName, out SupportOriginEvent @event)
    {
        switch (eventName)
        {
            case SupportSubscribedEvents.EstimationStarted:
                @event = SupportOriginEvent.EstimationStarted;
                return true;
            case SupportSubscribedEvents.ScopeSubmitted:
                @event = SupportOriginEvent.ScopeSubmitted;
                return true;
            case SupportSubscribedEvents.ReturnedToEstimation:
                @event = SupportOriginEvent.ReturnedToEstimation;
                return true;
            default:
                @event = default;
                return false;
        }
    }

    // Sin intento (null) falló el reclamo mismo: no se contó nada y el mensaje vuelve en el tick siguiente.
    private void LogFailure(Exception exception, SupportOutboxMessage record, int? attempts)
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
