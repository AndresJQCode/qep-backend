using BuildingBlocks.Infrastructure;
using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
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
/// Spec 901 §3.4: consume del outbox de plataforma <c>customers.customer.tax-data-changed.v1</c> y trae a los borradores de ese cliente
/// sus datos tributarios vigentes (<see cref="CustomerTaxDataApplier"/>). El lote y el reclamo son del <c>ClaimedOutboxConsumer</c> de
/// BuildingBlocks. Singleton.
/// <para>A diferencia del de Soporte, <b>no es una sola transacción</b>: un cliente puede tener muchos borradores, así que cada uno va en su
/// propio scope, su propia transacción y su propio guardado, y una falla en uno no deshace ni frena a los demás. Es seguro porque aplicar dos
/// veces no cambia nada, y dos réplicas no se pisan porque el aplicador toma el candado de la fila antes de leer.
/// Cada <see cref="DraftsPerRenewal"/> borradores renueva el reclamo; si ya lo tiene otra réplica, deja de recorrer y no marca nada.
/// El mensaje se marca procesado sólo si ningún borrador quedó pendiente; si alguno falla (un <c>RequestConcurrencyException</c>: el asesor
/// guardó a la vez) se reintenta siempre (5 s, 30 s, 5 min). Un total que no cabe (<see cref="QuotationsDomainException"/>) se registra y se
/// salta: reintentar daría lo mismo.</para>
/// <para>Sin efecto, y procesado: un payload malformado y el de una empresa con su eliminación pedida. No comprueba el módulo encendido:
/// sólo escribe cotizaciones de la empresa, y así no quedan borradores viejos al volver a activarlo.</para>
/// </summary>
internal sealed partial class QuotationsCustomerEventsProcessor(
    IServiceScopeFactory scopeFactory, ILogger<QuotationsCustomerEventsProcessor> logger)
{
    internal const string Consumer = "quotations.customer-events";

    /// <summary>Desde qué intento una falla se loguea en Error: el primero que deja la espera de 5 minutos por delante.</summary>
    internal const int ErrorAfterAttempts = 3;

    /// <summary>Cada cuántos borradores se renueva el reclamo del mensaje.</summary>
    internal const int DraftsPerRenewal = 10;

    private static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private readonly QuotationsClaimedOutboxConsumer claims = new(
        scopeFactory, new ClaimedOutboxOptions(Consumer, [QuotationsSubscribedEvents.CustomerTaxDataChanged], RetryDelays));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) belongs to tenant {TenantId}, which is being deleted; it is marked as processed without effect.")]
    private static partial void LogTenantDeleted(ILogger logger, Guid messageId, string eventName, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotation {QuotationId} of tenant {TenantId} cannot take its customer's tax data; it is skipped.")]
    private static partial void LogDraftSkipped(ILogger logger, Exception exception, Guid quotationId, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotations could not claim outbox message {MessageId}; it is retried on the next tick.")]
    private static partial void LogClaimFailed(ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotations failed to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; it is retried when its claim expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotations keeps failing to apply outbox message {MessageId} ({EventName}) on attempt {Attempt}; some drafts do not follow their customer. It is retried when its claim expires.")]
    private static partial void LogAttemptFailedRepeatedly(ILogger logger, Exception exception, Guid messageId, string eventName, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Another replica claimed outbox message {MessageId}; this one stops and leaves it to it.")]
    private static partial void LogClaimLost(ILogger logger, Guid messageId);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        claims.ProcessBatchAsync(ProcessAsync, LogFailure, cancellationToken);

    private async Task ProcessAsync(QuotationsClaimedMessage message, CancellationToken cancellationToken)
    {
        var record = message.Record;
        if (!CustomerEventPayloads.TryReadTaxDataChanged(record.PayloadJson, out var changed))
        {
            LogMalformed(logger, record.Id, record.EventName);
        }
        else if (await message.Services.GetRequiredService<ITenantDeletionState>()
                     .IsDeletionRequestedAsync(changed.TenantId, cancellationToken))
        {
            // Regla de eliminación de empresa: escribir ahora dejaría historial y auditoría en una empresa que nadie podría borrar.
            LogTenantDeleted(logger, record.Id, record.EventName, changed.TenantId);
        }
        else if (!await SyncDraftsAsync(message, changed, cancellationToken))
        {
            LogClaimLost(logger, record.Id);
            return;
        }

        var unitOfWork = message.Services.GetRequiredService<IQuotationsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await claims.MarkProcessedAsync(message, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // false: se perdió el reclamo.
    private async Task<bool> SyncDraftsAsync(
        QuotationsClaimedMessage message, CustomerTaxDataChanged changed, CancellationToken cancellationToken)
    {
        await WaitForWritersAsync(message.DbContext, changed, cancellationToken);
        var ids = await message.Services.GetRequiredService<IQuotationRepository>()
            .ListDraftIdsFollowingCustomerAsync(changed.TenantId, changed.CustomerId, cancellationToken);
        List<Exception> pending = [];
        for (var index = 0; index < ids.Count; index++)
        {
            if (index > 0 && index % DraftsPerRenewal == 0 && !await claims.RenewClaimAsync(message, cancellationToken))
            {
                return false;
            }

            var id = ids[index];
            try
            {
                // Un scope por borrador: su DbContext, su transacción (la del candado de la fila que toma el aplicador), su
                // lectura del cliente y su guardado.
                await using var scope = scopeFactory.CreateAsyncScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IQuotationsUnitOfWork>();
                await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
                var applier = scope.ServiceProvider.GetRequiredService<CustomerTaxDataApplier>();
                if (await applier.ApplyAsync(changed.TenantId, id, message.Now, cancellationToken))
                {
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
            }
            catch (QuotationsDomainException exception)
            {
                LogDraftSkipped(logger, exception, id.Value, changed.TenantId);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                pending.Add(exception);
            }
        }

        if (pending.Count > 0)
        {
            throw new AggregateException("Some drafts could not follow their customer; the message is retried.", pending);
        }

        return true;
    }

    // Spec 902: quien escribe un borrador toma el compartido del cliente antes de leerlo y lo sostiene hasta su commit. Tomar el
    // exclusivo espera a los que leyeron antes del cambio; se suelta enseguida, sin nada más tomado.
    private static async Task WaitForWritersAsync(
        QuotationsDbContext dbContext, CustomerTaxDataChanged changed, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            CustomerReferenceLock.Exclusive(changed.TenantId, changed.CustomerId), cancellationToken);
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
