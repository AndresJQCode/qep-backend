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
///
/// <para>Tarjeta 720: al final de cada pasada purga del outbox lo que dejaron las eliminaciones <c>Completed</c> vencidas
/// (<see cref="ITenantOutboxPurge"/>). Es posterior al cierre porque éste publica eventos, y se repite hasta no encontrar filas,
/// porque las de los consumidores que aún no terminan se retienen. Una falla se registra y se reintenta; no cambia la
/// eliminación.</para>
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Purging the outbox of tenant deletion {DeletionId} failed; it is retried after the purge delay.")]
    private static partial void LogOutboxPurgeFailed(ILogger logger, Exception exception, Guid deletionId);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop). Es el worker que ejecuta la eliminación: no pregunta la guarda de eliminación
    // (con ella no haría nada) y no es de ningún módulo.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(nameof(TenantDeletionWorker), PollInterval),
            DrainAsync,
            exception => LogTickFailed(logger, exception),
            stoppingToken);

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

        await PurgeOutboxesAsync(cancellationToken);
    }

    private async Task PurgeOutboxesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantOutboxPurgeClaim> claims;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            claims = await scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>()
                .ClaimOutboxPurgesAsync(now, BatchSize, cancellationToken);
        }

        foreach (var claim in claims)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            try
            {
                var found = await scope.ServiceProvider.GetRequiredService<ITenantOutboxPurge>()
                    .PurgeAsync(claim.TenantId, cancellationToken);
                // Con filas, aunque las haya borrado todas, se vuelve a mirar: un evento del cierre puede publicarse después.
                if (found == 0)
                {
                    await scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>()
                        .FinishOutboxPurgeAsync(claim.DeletionId, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogOutboxPurgeFailed(logger, exception, claim.DeletionId);
            }
        }
    }
}
