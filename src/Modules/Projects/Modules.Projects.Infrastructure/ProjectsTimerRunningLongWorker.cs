using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Modules.Tenancy.Application;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Spec 2026-12-20 §2 (rebanada 8): every <see cref="ProjectsWorkerOptions.RunningLongTimerIntervalMinutes"/> (5) it looks, tenant by tenant,
/// for timers that have been running <see cref="StoryTimer.RunningLongAfter"/> (8 hours) or more without a notice, and writes
/// <c>projects.timer.running-long.v1</c> for the bell of their owner. It never stops the timer. One notice per timer, however many replicas run
/// it: the mark is a conditional <c>UPDATE … WHERE running_long_notified_at IS NULL</c> in the same transaction as the event, so the loser of a
/// race updates zero rows and publishes nothing. One tenant's or one timer's failure is logged and the rest go on. It writes no audit: it is
/// an action of the system, not a change by a person.
/// </summary>
internal sealed partial class ProjectsTimerRunningLongWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ProjectsWorkerOptions> options,
    ILogger<ProjectsTimerRunningLongWorker> logger) : BackgroundService
{
    /// <summary>Timers looked at per tenant per tick, oldest first; what is left is picked up on the next tick.</summary>
    internal const int CandidatesPerTenant = 200;

    [LoggerMessage(Level = LogLevel.Error, Message = "Projects running-long timer tick failed; it runs again on the next interval.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The running-long notices of tenant {TenantId} failed with {ExceptionType}; they are tried again on the next tick.")]
    private static partial void LogTenantFailed(ILogger logger, Guid tenantId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The running-long notice of timer {TimerId} failed with {ExceptionType}; it is tried again on the next tick.")]
    private static partial void LogTimerFailed(ILogger logger, Guid timerId, string exceptionType);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, options.Value.RunningLongTimerIntervalMinutes)));
        do
        {
            try
            {
                // IClock is scoped in this application: it is read from a scope of the tick.
                DateTimeOffset now;
                await using (var scope = scopeFactory.CreateAsyncScope())
                {
                    now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
                }

                await RunOnceAsync(now, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                LogTickFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass over every tenant with a timer past the threshold. Returns how many notices it marked.</summary>
    internal async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Npgsql only writes UTC instants, and everything below is compared as instants.
        now = now.ToUniversalTime();
        var cutoff = StoryTimer.RunningLongCutoff(now);
        IReadOnlyList<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            tenantIds = await scope.ServiceProvider.GetRequiredService<TimerRunningLongStore>().ListTenantIdsAsync(cutoff, cancellationToken);
        }

        var marked = 0;
        foreach (var tenantId in tenantIds)
        {
            try
            {
                marked += await RunTenantAsync(tenantId, now, cutoff, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogTenantFailed(logger, tenantId, exception.GetType().Name);
            }
        }

        return marked;
    }

    private async Task<int> RunTenantAsync(Guid tenantId, DateTimeOffset now, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        IReadOnlyList<RunningLongTimer> candidates;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            // Spec 2026-12-09 §2.6: a tenant whose deletion was requested gets no notice. No cache.
            if (await scope.ServiceProvider.GetRequiredService<ITenantDeletionState>().IsDeletionRequestedAsync(tenantId, cancellationToken))
            {
                return 0;
            }

            candidates = await scope.ServiceProvider.GetRequiredService<TimerRunningLongStore>()
                .ListCandidatesAsync(tenantId, cutoff, CandidatesPerTenant, cancellationToken);
        }

        var marked = 0;
        foreach (var candidate in candidates)
        {
            try
            {
                if (await NotifyAsync(tenantId, candidate, now, cutoff, cancellationToken))
                {
                    marked++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogTimerFailed(logger, candidate.TimerId, exception.GetType().Name);
            }
        }

        return marked;
    }

    // One timer in its own scope and transaction: the mark and the event commit together or not at all.
    private async Task<bool> NotifyAsync(
        Guid tenantId, RunningLongTimer candidate, DateTimeOffset now, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var unitOfWork = services.GetRequiredService<IProjectsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var won = await services.GetRequiredService<TimerRunningLongStore>()
            .TryMarkAsync(tenantId, candidate.TimerId, cutoff, now, cancellationToken);
        if (!won)
        {
            // Another replica (or an earlier tick) marked it, or it was stopped since the read: nothing is published twice.
            return false;
        }

        services.GetRequiredService<TimerRunningLongEventPublisher>().Add(candidate, tenantId, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
