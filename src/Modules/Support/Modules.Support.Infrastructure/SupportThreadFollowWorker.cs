using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Support.Application;

namespace Modules.Support.Infrastructure;

/// <summary>
/// Soporte fase 2 (plan E2): corre <see cref="SupportThreadFollower"/> cada <see cref="SupportWorkerOptions.FollowIntervalSeconds"/>, una
/// pasada por tick, con cada elemento en su propio scope. Varias réplicas pueden correrlo a la vez: el seguimiento es idempotente por índices (plan E3). Un
/// tick que falla se registra y el siguiente lo intenta de nuevo.
/// </summary>
internal sealed partial class SupportThreadFollowWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<SupportWorkerOptions> options,
    ILogger<SupportThreadFollowWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Support thread follow tick failed; it runs again on the next interval.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop).
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(
                nameof(SupportThreadFollowWorker), TimeSpan.FromSeconds(Math.Max(1, options.Value.FollowIntervalSeconds))),
            token => RunOnceAsync(token),
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada con el lote configurado. Devuelve cuántos entrantes resolvió.</summary>
    internal Task<int> RunOnceAsync(CancellationToken cancellationToken) =>
        RunOnceAsync(Math.Max(1, options.Value.BatchSize), cancellationToken);

    /// <summary>Una pasada: los pendientes y después las filas sin clasificar que pasan solas. Cada lectura y cada elemento van en su
    /// propio scope (tarjeta 623): así cada uno vuelve a preguntar por las guardas de su empresa.</summary>
    internal async Task<int> RunOnceAsync(int batchSize, CancellationToken cancellationToken)
    {
        var resolved = 0;
        foreach (var inbound in await InScopeAsync(follower => follower.ListPendingAsync(batchSize, cancellationToken)))
        {
            if (await InScopeAsync(follower => follower.FollowAsync(inbound, cancellationToken)))
            {
                resolved++;
            }
        }

        foreach (var row in await InScopeAsync(follower => follower.ListReassignableAsync(batchSize, cancellationToken)))
        {
            if (await InScopeAsync(follower => follower.ReassignAsync(row, cancellationToken)))
            {
                resolved++;
            }
        }

        return resolved;
    }

    private async Task<T> InScopeAsync<T>(Func<SupportThreadFollower, Task<T>> step)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await step(scope.ServiceProvider.GetRequiredService<SupportThreadFollower>());
    }
}
