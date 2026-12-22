using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Spec 2026-12-20 §2 (rebanada 8): cada <see cref="ProjectsWorkerOptions.RunningLongTimerIntervalMinutes"/> (5) busca, tenant por tenant,
/// los cronómetros que llevan <see cref="StoryTimer.RunningLongAfter"/> (8 horas) o más corriendo sin aviso, y escribe
/// <c>projects.timer.running-long.v1</c> para la campanita de su dueño. Nunca detiene el cronómetro. Un aviso por cronómetro, sin importar
/// cuántas réplicas lo corran: la marca es un <c>UPDATE … WHERE running_long_notified_at IS NULL</c> condicional, en la misma transacción que
/// el evento, así que quien pierde la carrera actualiza cero filas y no publica nada. La falla de un tenant o de un cronómetro se registra y
/// los demás siguen. Un tenant con el módulo Proyectos apagado no recibe avisos y sus cronómetros quedan sin marca, para que salgan si lo prenden. No escribe auditoría: es una acción del sistema, no un cambio hecho por una persona.
/// </summary>
internal sealed partial class ProjectsTimerRunningLongWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ProjectsWorkerOptions> options,
    ILogger<ProjectsTimerRunningLongWorker> logger) : BackgroundService
{
    /// <summary>Cronómetros que se miran por tenant en cada tick, del más antiguo al más nuevo; lo que quede se toma en el siguiente tick.</summary>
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
                // IClock es scoped en esta aplicación: se lee desde un scope del tick.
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

    /// <summary>Una pasada por cada tenant con un cronómetro que ya pasó el umbral. Devuelve cuántos avisos marcó.</summary>
    internal async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Npgsql sólo escribe instantes en UTC, y todo lo que sigue se compara como instantes.
        now = now.ToUniversalTime();
        IReadOnlyList<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            tenantIds = await scope.ServiceProvider.GetRequiredService<TimerRunningLongStore>().ListTenantIdsAsync(now, cancellationToken);
        }

        var marked = 0;
        foreach (var tenantId in tenantIds)
        {
            try
            {
                marked += await RunTenantAsync(tenantId, now, cancellationToken);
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

    private async Task<int> RunTenantAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<RunningLongTimer> candidates;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            // Spec 2026-12-09 §2.6: un tenant con la eliminación pedida no recibe avisos. Sin caché.
            if (await scope.ServiceProvider.GetRequiredService<ITenantDeletionState>().IsDeletionRequestedAsync(tenantId, cancellationToken))
            {
                return 0;
            }

            // Un tenant con Proyectos apagado tampoco recibe avisos, y no se marca nada: al prenderlo, el aviso pendiente sale solo.
            // Un conjunto null (tenant del stub, sin fila) no bloquea, igual que TenantModuleGuard y los handlers de Proyectos.
            var modules = await scope.ServiceProvider.GetRequiredService<ITenantModules>().FindAsync(tenantId, cancellationToken);
            if (modules is not null && !modules.IsEnabled(TenantModuleKeys.Projects))
            {
                return 0;
            }

            candidates = await scope.ServiceProvider.GetRequiredService<TimerRunningLongStore>()
                .ListCandidatesAsync(tenantId, now, CandidatesPerTenant, cancellationToken);
        }

        var marked = 0;
        foreach (var candidate in candidates)
        {
            try
            {
                if (await NotifyAsync(candidate, now, cancellationToken))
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

    // Un cronómetro en su propio scope y transacción: la marca y el evento se confirman juntos o ninguno.
    private async Task<bool> NotifyAsync(RunningLongTimer candidate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var unitOfWork = services.GetRequiredService<IProjectsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var won = await services.GetRequiredService<TimerRunningLongStore>()
            .TryMarkAsync(candidate, now, cancellationToken);
        if (!won)
        {
            // Otra réplica (o un tick anterior) lo marcó, o lo detuvieron después de leerlo: nada se publica dos veces.
            return false;
        }

        services.GetRequiredService<TimerRunningLongEventPublisher>().Add(candidate, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
