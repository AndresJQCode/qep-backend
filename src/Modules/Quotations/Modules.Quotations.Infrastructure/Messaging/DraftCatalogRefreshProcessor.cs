using BuildingBlocks.Application;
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
    /// <summary>Desde qué intento una falla se loguea en Error.</summary>
    internal const int ErrorAfterAttempts = 3;

    private static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotation {QuotationId} of tenant {TenantId} cannot take the catalog prices; it is skipped.")]
    private static partial void LogDraftSkipped(ILogger logger, Exception exception, Guid quotationId, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Quotation {QuotationId} of tenant {TenantId} failed to take the catalog prices on attempt {Attempt}; it is retried.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid quotationId, Guid tenantId, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotation {QuotationId} of tenant {TenantId} keeps failing to take the catalog prices, attempt {Attempt}. It is retried.")]
    private static partial void LogAttemptFailedRepeatedly(ILogger logger, Exception exception, Guid quotationId, Guid tenantId, int attempt);

    /// <returns><c>true</c> si tomó alguna fila: el lote lleva un tope por tenant, así que puede haber más.</returns>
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
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IDraftCatalogRefreshQueue>()
                .DiscardAsync(refresh, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var attempt = refresh.Attempts + 1;
            if (attempt >= ErrorAfterAttempts)
            {
                LogAttemptFailedRepeatedly(logger, exception, refresh.QuotationId, refresh.TenantId, attempt);
            }
            else
            {
                LogAttemptFailed(logger, exception, refresh.QuotationId, refresh.TenantId, attempt);
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var nextAttempt = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow
                + RetryDelays[Math.Min(refresh.Attempts, RetryDelays.Count - 1)];
            await scope.ServiceProvider.GetRequiredService<IDraftCatalogRefreshQueue>()
                .RescheduleAsync(refresh, nextAttempt, cancellationToken);
            return true;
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
