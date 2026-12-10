using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure;

/// <summary>
/// Spec 2026-12-08, copia de <c>ShopifyCityCorrectionWorker</c>: reclama cada eliminación con un <c>UPDATE</c> que se commitea solo
/// (un solo ganador entre réplicas) y la procesa en su propio scope. Un intento que lanza deja el reclamo vivo y vuelve al vencer
/// el lease, que crece por intento; al <see cref="MaxAttempts"/> la eliminación queda <c>Failed</c> con el tipo y el mensaje del
/// error, y el operador la reintenta desde la consola.
/// </summary>
internal sealed partial class TenantDeletionWorker(
    IServiceScopeFactory scopeFactory, ILogger<TenantDeletionWorker> logger) : BackgroundService
{
    internal const int BatchSize = 10;

    internal const int MaxAttempts = 3;

    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    /// <summary>La espera después del intento n es <c>Leases[n - 1]</c>. El reclamo es a la vez el dueño del intento y no se
    /// renueva, así que cada una es mayor que la peor corrida (muchos objetos en R2); el reintento del operador no la espera.
    /// El primer intento además da de baja a los proveedores antes de purgar, con un tope de 3 min
    /// (<c>IntegrationsTenantProviderOffboarding.DefaultBudget</c>): a sus purgas les quedan al menos 7 de los 10 min. Los
    /// siguientes no repiten la baja (<c>TenantDeletionProcessor</c> la anota en <c>provider_offboarding</c> antes de purgar), así
    /// que su lease entero es para las purgas.</summary>
    internal static readonly IReadOnlyList<TimeSpan> Leases =
    [
        TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30),
    ];

    [LoggerMessage(Level = LogLevel.Error, Message = "Tenant deletion tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tenant deletion {DeletionId} failed on attempt {Attempt} of {MaxAttempts}; it is retried when its lease expires.")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid deletionId, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Tenant deletion {DeletionId} failed on its last attempt ({Attempt}); closing it as Failed: {Reason}.")]
    private static partial void LogGaveUp(ILogger logger, Exception exception, Guid deletionId, int attempt, string reason);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            try
            {
                await DrainAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogTickFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Una pasada (internal para las pruebas).</summary>
    internal async Task DrainAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> pending;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            pending = await scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>()
                .ListPendingAsync(now, BatchSize, cancellationToken);
        }

        foreach (var id in pending)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var queue = services.GetRequiredService<ITenantDeletionQueue>();
            var clock = services.GetRequiredService<IClock>();
            if (await queue.TryClaimAsync(id, clock.UtcNow, cancellationToken) is not { } attempt)
            {
                continue; // Otra réplica la tiene, o ya terminó desde que se armó el lote.
            }

            try
            {
                var deletion = await services.GetRequiredService<ITenantDeletionRepository>().FindAsync(id, cancellationToken);
                if (deletion is { Status: TenantDeletionStatus.Running })
                {
                    await services.GetRequiredService<TenantDeletionProcessor>().ProcessAsync(deletion, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (attempt < MaxAttempts)
                {
                    // El reclamo queda vivo: vuelve al vencer el lease de este intento.
                    LogAttemptFailed(logger, exception, id, attempt, MaxAttempts);
                    continue;
                }

                // La causa de fondo y no la que la envuelve: un DbUpdateException dice poco, su PostgresException dice qué pasó.
                var cause = exception.GetBaseException();
                var lastError = TenantDeletion.TruncateError($"{cause.GetType().Name}: {cause.Message}");
                LogGaveUp(logger, exception, id, attempt, lastError);
                await queue.MarkFailedAsync(id, lastError, cancellationToken);
            }
        }
    }
}
