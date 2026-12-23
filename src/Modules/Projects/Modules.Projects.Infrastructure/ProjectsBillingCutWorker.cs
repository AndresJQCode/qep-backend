using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Spec 2026-12-23 (tarjeta 653): cada <see cref="ProjectsWorkerOptions.BillingCutIntervalMinutes"/> (15) deja en borrador, empresa por empresa,
/// el cobro por horas de todo proyecto cuyo día de corte ya terminó en la zona de la empresa y que nadie ha atendido. El borrador nace a más
/// tardar ese tiempo después de la medianoche de la empresa, y si el proceso estuvo apagado se recupera en la corrida siguiente. Recorre
/// <b>todas</b> las páginas de proyectos. Cada borrador se crea en su propio scope y transacción por
/// <see cref="ProjectChargeWriter.CreateCutDraftAsync"/>, que marca el corte bajo el candado del consecutivo: con dos réplicas nace un solo
/// borrador y sale un solo evento. El borrador nunca se confirma solo. «Hoy» sale del instante del tick y de la zona de la empresa
/// (<see cref="ProjectDueCutReader"/>), nunca de UTC.
/// </summary>
internal sealed partial class ProjectsBillingCutWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ProjectsWorkerOptions> options,
    ILogger<ProjectsBillingCutWorker> logger) : BackgroundService
{
    /// <summary>Proyectos que se leen por página por defecto; la siguiente página sigue después del último <c>Id</c>.</summary>
    internal const int DefaultPageSize = 200;

    /// <summary>Proyectos por página. Es inyectable sólo para que una prueba recorra varias páginas sin sembrar cientos de proyectos.</summary>
    internal int PageSize { get; set; } = DefaultPageSize;

    [LoggerMessage(Level = LogLevel.Error, Message = "Projects billing-cut tick failed; it runs again on the next interval.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The billing cuts of tenant {TenantId} failed with {ExceptionType}; they are tried again on the next tick.")]
    private static partial void LogTenantFailed(ILogger logger, Guid tenantId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Drafting the billing cut of project {ProjectId} failed with {ExceptionType}; it is tried again on the next tick.")]
    private static partial void LogCutFailed(ILogger logger, Guid projectId, string exceptionType);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(
                nameof(ProjectsBillingCutWorker),
                TimeSpan.FromMinutes(Math.Max(1, options.Value.BillingCutIntervalMinutes))),
            PeriodicClock.WithNow(scopeFactory, RunOnceAsync),
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada por cada empresa con proyectos. Devuelve cuántos borradores creó.</summary>
    internal async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Npgsql sólo escribe instantes en UTC, y la fecha de «hoy» sale de este mismo instante.
        now = now.ToUniversalTime();
        IReadOnlyList<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            tenantIds = await scope.ServiceProvider.GetRequiredService<IProjectBillingCutFeed>().ListTenantIdsAsync(cancellationToken);
        }

        // Una empresa con la eliminación pedida o con Proyectos apagado no se toca ni se marca; al prenderlo, la corrida siguiente recupera.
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
        // Una empresa que no está activa (suspendida, o el tenant del stub sin fila) no recibe servicio ni se le marca el corte: al reactivarla, la
        // corrida siguiente recupera el último. El mismo criterio de ProjectsMilestoneDueWorker.
        if (await services.GetRequiredService<ITenantDirectory>().GetStatusAsync(new TenantId(tenantId), cancellationToken) != TenantStatus.Active)
        {
            return 0;
        }

        var feed = services.GetRequiredService<IProjectBillingCutFeed>();
        var reader = services.GetRequiredService<ProjectDueCutReader>();
        var created = 0;
        Guid? after = null;
        while (true)
        {
            var page = await feed.ListProjectsAsync(tenantId, after, PageSize, cancellationToken);
            foreach (var due in await reader.ListDueAsync(tenantId, now, page, cancellationToken))
            {
                if (await DraftAsync(tenantId, due, now, cancellationToken))
                {
                    created++;
                }
            }

            if (page.Count < PageSize)
            {
                return created;
            }

            after = page[^1].Id;
        }
    }

    // Un corte en su propio scope y transacción: la marca, el borrador, sus horas, la auditoría y el evento se confirman juntos o ninguno.
    // El fallo de uno se registra con el id del proyecto y el tipo de la excepción (sin nombres ni montos) y los demás siguen; como su marca no
    // avanzó, el tick siguiente lo reintenta.
    private async Task<bool> DraftAsync(Guid tenantId, ProjectDueCut due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
                .FindAsync(tenantId, due.ProjectId, cancellationToken);
            // Borrado entre la lectura de la página y ahora: no hay nada que cortar.
            return project is not null
                && await scope.ServiceProvider.GetRequiredService<ProjectChargeWriter>()
                    .CreateCutDraftAsync(tenantId, project, due, now, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogCutFailed(logger, due.ProjectId, exception.GetType().Name);
            return false;
        }
    }
}
