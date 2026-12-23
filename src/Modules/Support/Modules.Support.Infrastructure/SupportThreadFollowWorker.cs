using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Support.Application;

namespace Modules.Support.Infrastructure;

/// <summary>
/// Soporte fase 2 (plan E2): corre <see cref="SupportThreadFollower"/> cada <see cref="SupportWorkerOptions.FollowIntervalSeconds"/>, una
/// pasada por tick en su propio scope. Varias réplicas pueden correrlo a la vez: el seguimiento es idempotente por índices (plan E3). Un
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
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        return PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(nameof(SupportThreadFollowWorker), TimeSpan.FromSeconds(Math.Max(1, settings.FollowIntervalSeconds))),
            async token =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SupportThreadFollower>()
                    .ProcessBatchAsync(Math.Max(1, settings.BatchSize), token);
            },
            exception => LogTickFailed(logger, exception),
            stoppingToken);
    }
}
