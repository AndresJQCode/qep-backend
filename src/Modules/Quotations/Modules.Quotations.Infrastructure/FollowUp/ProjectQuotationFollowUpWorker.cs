using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Infrastructure.FollowUp;

/// <summary>
/// El seguimiento de las cotizaciones de proyecto enviadas (spec 796): cada
/// <see cref="QuotationsOptions.ProjectFollowUpSweepMinutes"/> (15) avisa al líder, empresa por empresa, las que no han tenido
/// respuesta en el plazo y las que están por vencer. Nunca le escribe al cliente. Recorre <b>todas</b> las páginas de envíos: un
/// tope por pasada taparía para siempre a los que quedan después. Cada aviso sale en su propio scope y transacción por
/// <see cref="ProjectQuotationFollowUpNotifier"/>, así que con dos réplicas sale uno solo. El fallo de un aviso o de una empresa se
/// registra con ids y el tipo de la excepción, sin nombres ni tokens, y los demás siguen; como queda sin marca, se reintenta en el
/// tick siguiente. No escribe historial ni auditoría: es una acción del sistema que no cambia la cotización.
/// </summary>
internal sealed partial class ProjectQuotationFollowUpWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<QuotationsOptions> options,
    ILogger<ProjectQuotationFollowUpWorker> logger) : BackgroundService
{
    /// <summary>Envíos por página. Es ajustable sólo para que una prueba recorra varias páginas sin sembrar cientos.</summary>
    internal int PageSize { get; set; } = 200;

    [LoggerMessage(Level = LogLevel.Error, Message = "Project quotation follow-up tick failed; it runs again on the next interval.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The quotation follow-up of tenant {TenantId} failed with {ExceptionType}; it is tried again on the next tick.")]
    private static partial void LogTenantFailed(ILogger logger, Guid tenantId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The follow-up notice of link {LinkId}, quotation {QuotationId}, failed with {ExceptionType}; it is tried again on the next tick.")]
    private static partial void LogNoticeFailed(ILogger logger, Guid linkId, Guid quotationId, string exceptionType);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(
                nameof(ProjectQuotationFollowUpWorker),
                TimeSpan.FromMinutes(Math.Max(1, options.Value.ProjectFollowUpSweepMinutes))),
            PeriodicClock.WithNow(scopeFactory, RunOnceAsync),
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada por cada empresa con envíos seguidos. Devuelve cuántos avisos publicó.</summary>
    internal async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Npgsql sólo escribe instantes en UTC.
        now = now.ToUniversalTime();
        IReadOnlyList<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            tenantIds = await scope.ServiceProvider.GetRequiredService<IProjectQuotationFollowUpStore>()
                .ListTenantIdsAsync(cancellationToken);
        }

        // Una empresa con la eliminación pedida o con Proyectos apagado no se toca ni se marca: al prenderlo dentro del plazo, el
        // aviso sale.
        return await TenantSweep.RunAsync(
            scopeFactory,
            tenantIds,
            tenantId => tenantId,
            TenantSweepGuards.ForModule(TenantModuleKeys.Projects.Value),
            (services, tenantId, token) => RunTenantAsync(services, tenantId, now, token),
            (tenantId, exception) => LogTenantFailed(logger, tenantId, exception.GetType().Name),
            cancellationToken);
    }

    // Una empresa que no está activa (suspendida, o sin fila) no recibe el aviso: la campana descarta eventos de más de 24 horas y se
    // perdería. Al reactivarla, la corrida siguiente recupera lo que siga vigente.
    private async Task<int> RunTenantAsync(IServiceProvider services, Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await services.GetRequiredService<ITenantDirectory>().GetStatusAsync(new TenantId(tenantId), cancellationToken)
            != TenantStatus.Active)
        {
            return 0;
        }

        var store = services.GetRequiredService<IProjectQuotationFollowUpStore>();
        var reader = services.GetRequiredService<ProjectQuotationFollowUpReader>();
        var published = 0;
        Guid? after = null;
        while (true)
        {
            var page = await store.ListCandidatesAsync(tenantId, after, PageSize, cancellationToken);
            foreach (var due in await reader.ListDueAsync(tenantId, now, page, cancellationToken))
            {
                if (await NotifyAsync(due, now, cancellationToken))
                {
                    published++;
                }
            }

            if (page.Count < PageSize)
            {
                return published;
            }

            after = page[^1].LinkId;
        }
    }

    private async Task<bool> NotifyAsync(ProjectFollowUpDue due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ProjectQuotationFollowUpNotifier>()
                .NotifyAsync(due, now, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogNoticeFailed(logger, due.LinkId, due.QuotationId, exception.GetType().Name);
            return false;
        }
    }
}
