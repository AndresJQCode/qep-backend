using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Infrastructure.Messaging;

/// <summary>
/// Spec 903 §3.2: actualiza los borradores encolados, cada uno en su scope y su transacción, así que una falla no deshace ni frena a
/// los demás. La toma de la fila (<c>FOR UPDATE SKIP LOCKED</c>) es el arriendo: si el proceso muere, el rollback la deja, y dos
/// réplicas no hacen el mismo borrador. Singleton.
/// </summary>
internal sealed partial class DraftCatalogRefreshProcessor(
    IServiceScopeFactory scopeFactory, ILogger<DraftCatalogRefreshProcessor> logger)
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Quotation {QuotationId} of tenant {TenantId} cannot take the catalog prices; it is skipped.")]
    private static partial void LogDraftSkipped(ILogger logger, Exception exception, Guid quotationId, Guid tenantId);

    [LoggerMessage(Message = "Quotation {QuotationId} of tenant {TenantId} failed to take the catalog prices on attempt {Attempt}; it is retried.")]
    private static partial void LogAttemptFailed(
        ILogger logger, LogLevel level, Exception exception, Guid quotationId, Guid tenantId, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotation {QuotationId} of tenant {TenantId} could not leave the catalog refresh queue or be moved in it; its row stays and is retried.")]
    private static partial void LogSettleFailed(ILogger logger, Exception exception, Guid quotationId, Guid tenantId);

    /// <returns><c>true</c> si movió alguna fila (la actualizó, la descartó o la reagendó): el lote lleva un tope por tenant, así que
    /// puede haber más. <c>false</c> si no movió ninguna: no había vencidas, las tiene otra réplica, o fallaron y tampoco se pudieron
    /// descartar ni reagendar.</returns>
    public async Task<bool> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DraftCatalogRefresh> due;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            due = await scope.ServiceProvider.GetRequiredService<IDraftCatalogRefreshQueue>()
                .ListDueAsync(scope.ServiceProvider.GetRequiredService<IClock>().UtcNow, cancellationToken);
        }

        var taken = false;
        foreach (var refresh in due)
        {
            taken |= await ProcessAsync(refresh, cancellationToken);
        }

        return taken;
    }

    private async Task<bool> ProcessAsync(DraftCatalogRefresh refresh, CancellationToken cancellationToken)
    {
        try
        {
            return await RefreshAsync(refresh, cancellationToken);
        }
        catch (QuotationsDomainException exception)
        {
            // Un total que no cabe: reintentar daría lo mismo. La fila sale y el borrador queda como estaba, salvo que un
            // cambio posterior la haya vuelto a encolar.
            LogDraftSkipped(logger, exception, refresh.QuotationId, refresh.TenantId);
            return await SettleAsync(
                refresh, (queue, _) => queue.DiscardAsync(refresh, cancellationToken), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var attempt = refresh.Attempts + 1;
            var level = QuotationsRetryPolicy.LevelFor(attempt);
            LogAttemptFailed(
                logger, level, exception, refresh.QuotationId, refresh.TenantId, attempt);

            return await SettleAsync(
                refresh,
                (queue, now) => queue.RescheduleAsync(
                    refresh, now + InboxClaims.LeaseFor(QuotationsRetryPolicy.Delays, attempt), cancellationToken),
                cancellationToken);
        }
    }

    // Descartar o reagendar la fila de un borrador que falló. Si eso también falla, la fila se queda como estaba (la transacción del
    // borrador ya se deshizo) y el lote sigue. false: no se movió nada, así que no hay motivo para otro tick enseguida.
    private async Task<bool> SettleAsync(
        DraftCatalogRefresh refresh,
        Func<IDraftCatalogRefreshQueue, DateTimeOffset, Task> settle,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await settle(
                services.GetRequiredService<IDraftCatalogRefreshQueue>(), services.GetRequiredService<IClock>().UtcNow);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogSettleFailed(logger, exception, refresh.QuotationId, refresh.TenantId);
            return false;
        }
    }

    // Con un tenant en eliminación la fila sólo se descarta.
    private async Task<bool> RefreshAsync(DraftCatalogRefresh refresh, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var unitOfWork = services.GetRequiredService<IQuotationsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!await services.GetRequiredService<IDraftCatalogRefreshQueue>()
                .TryTakeAsync(refresh.QuotationId, cancellationToken))
        {
            return false;
        }

        if (!await services.GetRequiredService<ITenantDeletionState>()
                .IsDeletionRequestedAsync(refresh.TenantId, cancellationToken)
            && await services.GetRequiredService<CatalogPricingApplier>()
                .ApplyAsync(refresh.TenantId, refresh.QuotationId, cancellationToken))
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
