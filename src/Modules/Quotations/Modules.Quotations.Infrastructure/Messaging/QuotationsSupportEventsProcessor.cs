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
/// Spec 2026-12-15 (CA-3, CA-6, D-9): consume del outbox de plataforma <c>support.ticket.assignee-released.v1</c> y delega en
/// <see cref="ProjectEstimationTaskReassignedApplier"/> cuando es la reasignación de una tarea. El lote y el reclamo son del
/// <c>ClaimedOutboxConsumer</c> de BuildingBlocks (reclamo de 2 minutos mientras procesa, la curva tras una falla, marca condicional): el
/// cambio de estimador, su auditoría y el inbox se confirman en la misma transacción. Un mensaje que falla (un
/// <c>RequestConcurrencyException</c>: alguien tocó la cotización a la vez) se reintenta siempre (5 s, 30 s, 5 min), nunca se descarta.
/// Singleton.
/// <para>Sin efecto, y procesado: un payload malformado (se registra), un mensaje que no es la reasignación de una tarea
/// (<c>isInternal</c> con <c>reason == Reassigned</c>; los demás son de otros consumidores y no cuentan como falla) y el de una empresa
/// con su eliminación pedida (<see cref="ITenantDeletionState"/>, sin caché), que no escribe nada de la empresa.</para>
/// </summary>
internal sealed partial class QuotationsSupportEventsProcessor(
    IServiceScopeFactory scopeFactory, ILogger<QuotationsSupportEventsProcessor> logger)
{
    internal const string Consumer = "quotations.support-events";

    /// <summary>Desde qué intento una falla se loguea en Error: el primero que deja la espera de 5 minutos por delante.</summary>
    internal const int ErrorAfterAttempts = 3;

    private static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private readonly QuotationsClaimedOutboxConsumer claims = new(
        scopeFactory, new ClaimedOutboxOptions(Consumer, [QuotationsSubscribedEvents.SupportAssigneeReleased], RetryDelays));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) belongs to tenant {TenantId}, which is being deleted; it is marked as processed without effect.")]
    private static partial void LogTenantDeleted(ILogger logger, Guid messageId, string eventName, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Outbox message {MessageId} ({EventName}) is not the reassignment of a task; it is marked as processed without effect.")]
    private static partial void LogNotAReassignment(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Task {TaskId} of tenant {TenantId} was reassigned; the estimator of its quotation follows its new assignee.")]
    private static partial void LogEstimatorMoved(ILogger logger, Guid tenantId, Guid taskId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotations could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotations failed to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its claim expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotations keeps failing to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; the estimator does not follow its estimation task. It is retried when its claim expires.")]
    private static partial void LogAttemptFailedRepeatedly(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        claims.ProcessBatchAsync(ProcessAsync, LogFailure, cancellationToken);

    private async Task ProcessAsync(QuotationsClaimedMessage message, CancellationToken cancellationToken)
    {
        var unitOfWork = message.Services.GetRequiredService<IQuotationsUnitOfWork>();
        var record = message.Record;

        // El reclamo ya se commiteó solo; desde acá todo va en una transacción. Sin Commit, el Dispose la deshace.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!SupportEventPayloads.TryReadAssigneeReleased(record.PayloadJson, out var released))
        {
            LogMalformed(logger, record.Id, record.EventName);
        }
        else if (!released.IsInternal || released.Reason != QuotationsSubscribedEvents.SupportReassignedReason)
        {
            LogNotAReassignment(logger, record.Id, record.EventName);
        }
        else if (await message.Services.GetRequiredService<ITenantDeletionState>()
                     .IsDeletionRequestedAsync(released.TenantId, cancellationToken))
        {
            // Regla de eliminación de empresa: el purgador pudo correr ya, y escribir ahora (estimador, auditoría) dejaría filas en una
            // empresa que nadie podría borrar. Procesado sin efecto y sin contar como falla: reintentarlo no cambia nada.
            LogTenantDeleted(logger, record.Id, record.EventName, released.TenantId);
        }
        else if (await message.Services.GetRequiredService<ProjectEstimationTaskReassignedApplier>()
                     .ApplyAsync(released.TenantId, released.TicketId, message.Now, cancellationToken))
        {
            LogEstimatorMoved(logger, released.TenantId, released.TicketId);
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
