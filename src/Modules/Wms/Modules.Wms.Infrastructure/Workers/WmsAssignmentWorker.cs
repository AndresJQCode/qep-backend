using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.Infrastructure.Workers;

/// <summary>
/// Spec 2026-11-30 §5.4 (R4): el motor de asignación automática. Espera en la cola <see cref="DoorbellQueues.WmsAssignment"/> (la timbra cada
/// upsert en <c>wms.assignment_wakeups</c> que hace <c>WmsUnitOfWork</c>), con su red de seguridad o la oferta que vence primero. Cada pasada:
/// (1) retira las ofertas vencidas (<c>OfferExpired</c>), (2) toma bodegas pedidas con <c>SKIP LOCKED</c> y una marca, (3) por bodega suelta
/// las ofertas de quien dejó de estar disponible (<c>OfferReleased</c>), arma el plan sin candados y aplica cada par revalidándolo bajo el
/// candado del operario y el de la tarea, y (4) borra el pedido si nadie lo renovó mientras corría. Dos réplicas se reparten las bodegas y,
/// aunque coincidieran, la revalidación impide ofrecer dos veces. Cada paso en un scope propio.
/// </summary>
internal sealed partial class WmsAssignmentWorker(
    IQueueDoorbell doorbell,
    IServiceScopeFactory scopeFactory,
    IOptions<WmsWorkerOptions> options,
    ILogger<WmsAssignmentWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Wms assignment engine pass failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Wms assignment engine failed on warehouse {WarehouseId} of tenant {TenantId}.")]
    private static partial void LogWarehouseFailed(ILogger logger, Guid tenantId, Guid warehouseId, Exception exception);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(options.Value.WorkerStartupSeconds), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        using var listener = doorbell.Listen(DoorbellQueues.WmsAssignment);
        await DoorbellPolling.RunAsync(
            listener,
            TimeSpan.FromSeconds(options.Value.AssignmentEngineSeconds),
            DoorbellQueues.SafetyNet(DoorbellQueues.WmsAssignment),
            async token =>
            {
                try
                {
                    return await RunOnceAsync(token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogTickFailed(logger, exception);
                    return null;
                }
            },
            stoppingToken);
    }

    /// <summary>Una pasada completa. Devuelve cuánto falta para la próxima (cero si quedó trabajo), o <c>null</c> si no hay nada pendiente.
    /// Cada pasada reconcilia antes (revisión I-1): pide las bodegas con tareas <c>Automatic</c> libres y alguien disponible, para que ninguna
    /// dependa de que se haya escrito su despertador. Sin estado en el worker (no es un singleton con memoria: <c>MultiReplicaInventory</c>):
    /// la cadencia la pone la marca con que la reconciliación crea la fila.</summary>
    public async Task<TimeSpan?> RunOnceAsync(CancellationToken cancellationToken)
    {
        await ExpireOffersAsync(cancellationToken);
        await ReconcileAsync(cancellationToken);

        IReadOnlyList<ClaimedWakeup> claimed;
        do
        {
            claimed = await InScopeAsync((engine, now) => engine.ClaimWakeupsAsync(now, cancellationToken));
            foreach (var wakeup in claimed)
            {
                try
                {
                    await RunWarehouseAsync(wakeup, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // La marca vence sola (AutoAssignmentStore.ClaimLease) y otra pasada la retoma; las demás bodegas siguen.
                    LogWarehouseFailed(logger, wakeup.TenantId, wakeup.WarehouseId, exception);
                }
            }
        }
        while (claimed.Count == AutoAssignmentEngine.WakeupBatchSize);

        return await InScopeAsync((engine, now) => engine.NextDueAsync(now, cancellationToken));
    }

    /// <summary>Revisión I-1: la reconciliación. Las filas que crea nacen marcadas por <see cref="WmsWorkerOptions.AssignmentEngineSeconds"/>:
    /// una bodega que se pide sola en cada pasada (alguien disponible pero inalcanzable, todos en enfriamiento) se mira a ese ritmo y no en un
    /// bucle (el <c>INSERT</c> timbra la cola). Devuelve cuántas bodegas pidió.</summary>
    public Task<int> ReconcileAsync(CancellationToken cancellationToken) =>
        InScopeAsync((engine, now) =>
            engine.ReconcileAsync(now, now.AddSeconds(options.Value.AssignmentEngineSeconds), cancellationToken));

    private async Task ExpireOffersAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<PendingOffer> expired;
        do
        {
            expired = await InScopeAsync((engine, now) => engine.ListExpiredOffersAsync(now, cancellationToken));
            foreach (var offer in expired)
            {
                await InScopeAsync((engine, now) => engine.WithdrawAsync(offer, now, expired: true, cancellationToken));
            }
        }
        while (expired.Count == AutoAssignmentEngine.ExpiryBatchSize);
    }

    private async Task RunWarehouseAsync(ClaimedWakeup wakeup, CancellationToken cancellationToken)
    {
        var released = await InScopeAsync((engine, _) => engine.ListOffersToReleaseAsync(wakeup, cancellationToken));
        foreach (var offer in released)
        {
            await InScopeAsync((engine, now) => engine.WithdrawAsync(offer, now, expired: false, cancellationToken));
        }

        var pass = await InScopeAsync((engine, now) => engine.PlanAsync(wakeup, now, cancellationToken));
        var missed = false;
        foreach (var offer in pass.Offers)
        {
            missed |= !await InScopeAsync((engine, now) => engine.OfferAsync(wakeup, offer, now, cancellationToken));
        }

        // Revisión I-1: con trabajo pendiente (un par que no se aplicó, una falla de alcanzabilidad, un enfriamiento que termina) la fila no
        // se borra: se queda marcada hasta el primero de esos momentos.
        await InScopeAsync(async (engine, now) =>
        {
            var retryAt = missed ? now + AutoAssignmentEngine.RetryDelay : (DateTimeOffset?)null;
            if (pass.RetryAt is { } later && (retryAt is null || later < retryAt))
            {
                retryAt = later;
            }

            await engine.FinishAsync(wakeup, retryAt, cancellationToken);
            return true;
        });
    }

    // El reloj y el motor son scoped: se resuelven por paso, con su propio DbContext.
    private async Task<T> InScopeAsync<T>(Func<AutoAssignmentEngine, DateTimeOffset, Task<T>> step)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
        return await step(scope.ServiceProvider.GetRequiredService<AutoAssignmentEngine>(), now);
    }
}
