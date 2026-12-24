using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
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

    // Tarjeta 594: el ciclo es el común (PeriodicLoop) y la hora se lee por tick en su propio scope (PeriodicClock).
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(
                nameof(ProjectsTimerRunningLongWorker),
                TimeSpan.FromMinutes(Math.Max(1, options.Value.RunningLongTimerIntervalMinutes))),
            PeriodicClock.WithNow(scopeFactory, RunOnceAsync),
            exception => LogTickFailed(logger, exception),
            stoppingToken);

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

        // Spec 2026-12-09 §2.6 y tarjeta iO8f9mKp: un tenant con la eliminación pedida no recibe avisos, y uno con Proyectos apagado tampoco, y
        // no se marca nada: al prenderlo, el aviso pendiente sale solo. Las dos guardas son las del recorrido común, sin caché. Un conjunto
        // de módulos null (tenant del stub, sin fila) no bloquea, igual que TenantModuleGuard y los handlers de Proyectos.
        return await TenantSweep.RunAsync(
            scopeFactory,
            tenantIds,
            tenantId => tenantId,
            TenantSweepGuards.ForModule(TenantModuleKeys.Projects.Value),
            (services, tenantId, token) => RunTenantAsync(services, tenantId, now, token),
            (tenantId, exception) => LogTenantFailed(logger, tenantId, exception.GetType().Name),
            cancellationToken);
    }

    private async Task<int> RunTenantAsync(IServiceProvider services, Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var candidates = await services.GetRequiredService<TimerRunningLongStore>()
            .ListCandidatesAsync(tenantId, now, CandidatesPerTenant, cancellationToken);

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
