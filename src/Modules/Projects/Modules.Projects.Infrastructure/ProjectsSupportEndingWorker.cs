using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Projects.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Tarjeta 806: cada <see cref="ProjectsWorkerOptions.SupportEndingIntervalMinutes"/> (15) avisa, empresa por empresa, los cierres cuyo plazo de
/// soporte está por vencer en la zona de la empresa y que todavía no se avisaron. El plazo corto lo avisa el propio cierre; este proceso es el
/// aviso de los demás y la red de aquél. Recorre <b>todas</b> las páginas de lo que el feed trae. Los días sólo se saben después de leer el plan:
/// la primera vez que lee el de un cierre guarda su ventana del aviso (tarjeta 848), y desde ahí el feed sólo lo trae si «hoy» cae dentro. Un
/// plan ausente o ilegible no deja ventana y se relee en cada corrida. Cada aviso va en su propio scope y transacción por <see cref="ProjectSupportNoticeWriter.NotifyEndingAsync"/>: con dos réplicas sale un solo evento por cierre.
/// </summary>
internal sealed partial class ProjectsSupportEndingWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ProjectsWorkerOptions> options,
    ILogger<ProjectsSupportEndingWorker> logger) : BackgroundService
{
    /// <summary>Proyectos por página. Es inyectable sólo para que una prueba recorra varias páginas sin sembrar cientos de proyectos.</summary>
    internal int PageSize { get; set; } = ProjectDueSweep.DefaultPageSize;

    [LoggerMessage(Level = LogLevel.Error, Message = "Projects support-ending tick failed; it runs again on the next interval.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The ending support terms of tenant {TenantId} failed with {ExceptionType}; they are tried again on the next tick.")]
    private static partial void LogTenantFailed(ILogger logger, Guid tenantId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notifying the ending support term of project {ProjectId} failed with {ExceptionType}; it is tried again on the next tick.")]
    private static partial void LogProjectFailed(ILogger logger, Guid projectId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Saving the support notice windows of tenant {TenantId} failed with {ExceptionType}; those closings are read again on the next tick.")]
    private static partial void LogWindowsFailed(ILogger logger, Guid tenantId, string exceptionType);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(
                nameof(ProjectsSupportEndingWorker),
                TimeSpan.FromMinutes(Math.Max(1, options.Value.SupportEndingIntervalMinutes))),
            PeriodicClock.WithNow(scopeFactory, RunOnceAsync),
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada por cada empresa con proyectos cerrados y cotizados. Devuelve cuántos avisos publicó.</summary>
    internal async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Npgsql sólo escribe instantes en UTC, y la fecha de «hoy» sale de este mismo instante.
        now = now.ToUniversalTime();
        IReadOnlyList<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            tenantIds = await scope.ServiceProvider.GetRequiredService<IProjectSupportFeed>().ListTenantIdsAsync(cancellationToken);
        }

        // Una empresa con la eliminación pedida o con Proyectos apagado no se toca; al prenderlo, la corrida siguiente recupera lo pendiente.
        return await TenantSweep.RunAsync(
            scopeFactory,
            tenantIds,
            tenantId => tenantId,
            TenantSweepGuards.ForModule(TenantModuleKeys.Projects.Value),
            (services, tenantId, token) => RunTenantAsync(services, tenantId, now, token),
            (tenantId, exception) => LogTenantFailed(logger, tenantId, exception.GetType().Name),
            cancellationToken);
    }

    // Una empresa que no está activa tampoco se avisa ni se marca (ProjectDueSweep): la campana descarta eventos de más de 24 horas, así que
    // marcar durante la suspensión perdería el aviso.
    private async Task<int> RunTenantAsync(IServiceProvider services, Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var feed = services.GetRequiredService<IProjectSupportFeed>();
        var reader = services.GetRequiredService<ProjectSupportEndingReader>();
        var windows = services.GetRequiredService<IProjectSupportNoticeWindowStore>();
        // Una sola vez por empresa y corrida: la consulta y el lector miran el mismo día.
        var today = await reader.TodayAsync(tenantId, now, cancellationToken);
        return await ProjectDueSweep.RunTenantAsync(
            scopeFactory,
            services,
            tenantId,
            PageSize,
            (after, take, token) => feed.ListProjectsAsync(tenantId, today, after, take, token),
            project => project.Id,
            async (page, token) =>
            {
                var read = await reader.ReadPageAsync(tenantId, today, page, token);
                // La ventana sólo ahorra lecturas: si no se puede guardar, los avisos de la página salen igual y esos cierres se releen.
                try
                {
                    await windows.RecordAsync(tenantId, read.Windows, now, token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogWindowsFailed(logger, tenantId, exception.GetType().Name);
                }

                return read.Ending;
            },
            (provider, due, token) => provider.GetRequiredService<ProjectSupportNoticeWriter>().NotifyEndingAsync(tenantId, due, now, token),
            (due, exception) => LogProjectFailed(logger, due.ProjectId, exception.GetType().Name),
            cancellationToken);
    }
}
