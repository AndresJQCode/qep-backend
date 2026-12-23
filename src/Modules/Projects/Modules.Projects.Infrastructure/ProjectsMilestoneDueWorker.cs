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
/// Spec 2026-12-22 (tarjeta 640): cada <see cref="ProjectsWorkerOptions.MilestoneDueIntervalMinutes"/> (15) deja cobrable, empresa por empresa, todo
/// hito por fecha que ya llegó a su día en la zona de la empresa y que nadie ha tocado. El hito queda cobrable a más tardar ese tiempo después de
/// la medianoche de la empresa. Recorre <b>todas</b> las páginas de proyectos: qué proyecto tiene un hito vencido sólo se sabe después de leer su
/// plan, así que un tope fijo por pasada taparía para siempre a los que quedan después. Cada cobro se crea en su propio scope y transacción por
/// <see cref="ProjectChargeWriter.ChargeDueMilestoneAsync"/>, que toma el mismo candado que marcar a mano: con dos réplicas nace un solo cobro y sale
/// un solo evento. «Hoy» sale del instante del tick y de la zona de la empresa (<see cref="ProjectDueMilestoneReader"/>), nunca de UTC.
/// </summary>
internal sealed partial class ProjectsMilestoneDueWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ProjectsWorkerOptions> options,
    ILogger<ProjectsMilestoneDueWorker> logger) : BackgroundService
{
    /// <summary>Proyectos que se leen por página por defecto; la siguiente página sigue después del último <c>Id</c>.</summary>
    internal const int DefaultPageSize = 200;

    /// <summary>Proyectos por página. Es inyectable sólo para que una prueba recorra varias páginas sin sembrar cientos de proyectos.</summary>
    internal int PageSize { get; set; } = DefaultPageSize;

    [LoggerMessage(Level = LogLevel.Error, Message = "Projects milestone-due tick failed; it runs again on the next interval.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The due milestones of tenant {TenantId} failed with {ExceptionType}; they are tried again on the next tick.")]
    private static partial void LogTenantFailed(ILogger logger, Guid tenantId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Charging the due milestone {MilestoneId} of project {ProjectId} failed with {ExceptionType}; it is tried again on the next tick.")]
    private static partial void LogMilestoneFailed(ILogger logger, Guid projectId, Guid? milestoneId, string exceptionType);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop) y la hora se lee por tick en su propio scope (PeriodicClock).
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(
                nameof(ProjectsMilestoneDueWorker),
                TimeSpan.FromMinutes(Math.Max(1, options.Value.MilestoneDueIntervalMinutes))),
            PeriodicClock.WithNow(scopeFactory, RunOnceAsync),
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada por cada empresa con proyectos nacidos de una cotización. Devuelve cuántos cobros creó.</summary>
    internal async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Npgsql sólo escribe instantes en UTC, y la fecha de «hoy» sale de este mismo instante.
        now = now.ToUniversalTime();
        IReadOnlyList<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            tenantIds = await scope.ServiceProvider.GetRequiredService<IProjectDueMilestoneFeed>().ListTenantIdsAsync(cancellationToken);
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

    private async Task<int> RunTenantAsync(IServiceProvider services, Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Una empresa que no está activa (suspendida, o el tenant del stub sin fila) no recibe servicio: crear un cobro es crear dinero, y el aviso se
        // perdería durante la suspensión porque la campana descarta eventos de más de 24 horas. Al reactivarla, la corrida siguiente recupera lo
        // pendiente: el hito sigue sin cobro. Es el criterio de LoansGenerationProcessor.
        if (await services.GetRequiredService<ITenantDirectory>().GetStatusAsync(new TenantId(tenantId), cancellationToken) != TenantStatus.Active)
        {
            return 0;
        }

        var feed = services.GetRequiredService<IProjectDueMilestoneFeed>();
        var reader = services.GetRequiredService<ProjectDueMilestoneReader>();
        var created = 0;
        Guid? after = null;
        while (true)
        {
            var page = await feed.ListProjectsAsync(tenantId, after, PageSize, cancellationToken);
            foreach (var due in await reader.ListDueAsync(tenantId, now, page, cancellationToken))
            {
                if (await ChargeAsync(tenantId, due, now, cancellationToken))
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

    // Un hito en su propio scope y transacción: el cobro, su auditoría y su evento se confirman juntos o ninguno.
    // El fallo de uno se registra con sus ids y el tipo de la excepción (sin nombres ni montos) y los demás siguen; como continúa sin cobro, el
    // tick siguiente lo reintenta.
    private async Task<bool> ChargeAsync(Guid tenantId, ProjectDueMilestone due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ProjectChargeWriter>()
                .ChargeDueMilestoneAsync(tenantId, due, now, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogMilestoneFailed(logger, due.ProjectId, due.Target.MilestoneId, exception.GetType().Name);
            return false;
        }
    }
}
