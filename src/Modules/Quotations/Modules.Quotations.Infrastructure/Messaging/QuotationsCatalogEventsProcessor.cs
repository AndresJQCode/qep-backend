using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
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
/// Spec 903 §3.2: consume del outbox de plataforma <c>catalog.pricing.changed.v1</c> y sólo lo expande a filas de la cola de borradores
/// (<see cref="IDraftCatalogRefreshQueue"/>), en la misma transacción que marca el mensaje: un cambio de tasa o de lista toca miles de
/// borradores y actualizarlos aquí pasaría el arriendo y frenaría a los demás tenants. Los actualiza
/// <see cref="DraftCatalogRefreshProcessor"/>. Singleton.
/// <para>Spec 917: el lote se reparte entre tenants (el evento lleva el tenant en <c>correlation_id</c>), y un mensaje de todo el
/// tenant termina, en su misma transacción, los que ya cubre.</para>
/// <para>Sin efecto, y procesado: un payload malformado y el de una empresa con su eliminación pedida.</para>
/// </summary>
internal sealed partial class QuotationsCatalogEventsProcessor(
    IServiceScopeFactory scopeFactory, ILogger<QuotationsCatalogEventsProcessor> logger)
{
    internal const string Consumer = "quotations.catalog-events";

    /// <summary>Cuántos mensajes termina de una vez uno de todo el tenant.</summary>
    private const int MaxCovered = 500;

    private readonly QuotationsClaimedOutboxConsumer claims = new(
        scopeFactory,
        new ClaimedOutboxOptions(
            Consumer,
            [QuotationsSubscribedEvents.CatalogPricingChanged],
            QuotationsRetryPolicy.Delays,
            fairByCorrelation: true));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) has a malformed payload; it is marked as processed without effect.")]
    private static partial void LogMalformed(ILogger logger, Guid messageId, string eventName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({EventName}) belongs to tenant {TenantId}, which is being deleted; it is marked as processed without effect.")]
    private static partial void LogTenantDeleted(ILogger logger, Guid messageId, string eventName, Guid tenantId);

    public Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        claims.ProcessBatchAsync(ProcessAsync, LogFailure, cancellationToken);

    private async Task ProcessAsync(QuotationsClaimedMessage message, CancellationToken cancellationToken)
    {
        var record = message.Record;
        CatalogPricingChanged? effective = null;
        if (!CatalogEventPayloads.TryReadPricingChanged(record.PayloadJson, out var changed))
        {
            LogMalformed(logger, record.Id, record.EventName);
        }
        else if (await message.Services.GetRequiredService<ITenantDeletionState>()
                     .IsDeletionRequestedAsync(changed.TenantId, cancellationToken))
        {
            LogTenantDeleted(logger, record.Id, record.EventName, changed.TenantId);
        }
        else
        {
            effective = changed;
        }

        var unitOfWork = message.Services.GetRequiredService<IQuotationsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (effective is not null)
        {
            // Antes de encolar: un mensaje visible aquí ya tiene su cambio confirmado, y cada borrador relee el catálogo después.
            // Uno que llegue más tarde no está en la lista y se procesa aparte.
            // null: el mensaje es de variantes y no cubre a ningún otro.
            var covered = effective.VariantIds is null
                ? await ListCoveredAsync(message, effective.TenantId, cancellationToken)
                : null;
            await message.Services.GetRequiredService<IDraftCatalogRefreshQueue>()
                .EnqueueAsync(effective.TenantId, effective.VariantIds, message.Now, cancellationToken);
            if (covered is not null)
            {
                await claims.FinishUnclaimedAsync(message, covered, cancellationToken);
            }
        }

        await claims.MarkProcessedAsync(message, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Los demás mensajes del mismo evento y tenant sin fila en el inbox. Uno malformado no entra: sigue su camino y deja su log.
    private static async Task<IReadOnlyList<Guid>> ListCoveredAsync(
        QuotationsClaimedMessage message, Guid tenantId, CancellationToken cancellationToken)
    {
        var dbContext = message.DbContext;
        var record = message.Record;
        var correlationId = tenantId.ToString();
        var candidates = await dbContext.Outbox
            .AsNoTracking()
            .Where(other => other.EventName == record.EventName && other.CorrelationId == correlationId && other.Id != record.Id)
            .Where(other => !dbContext.Inbox.Any(entry => entry.Consumer == Consumer && entry.MessageId == other.Id))
            .OrderBy(other => other.OccurredAt)
            .Take(MaxCovered)
            .ToListAsync(cancellationToken);
        return
        [
            .. candidates
                .Where(other => CatalogEventPayloads.TryReadPricingChanged(other.PayloadJson, out var changed)
                    && changed.TenantId == tenantId)
                .Select(other => other.Id),
        ];
    }

    private void LogFailure(Exception exception, QuotationsOutboxMessage record, int? attempts) =>
        QuotationsRetryPolicy.LogOutboxFailure(
            logger, exception, record, attempts, "some drafts do not follow the catalog");
}
