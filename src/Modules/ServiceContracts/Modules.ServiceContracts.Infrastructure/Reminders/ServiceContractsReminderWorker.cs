using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.ServiceContracts.Application;
using Modules.ServiceContracts.Infrastructure.Persistence;
using Modules.Tenancy.Domain;

namespace Modules.ServiceContracts.Infrastructure.Reminders;

/// <summary>
/// Despierta cada <c>ServiceContracts:SweepMinutes</c> (copia de <c>QuotationExpirationWorker</c>) y corre la corrida diaria de cada tenant
/// con servicios de cobro (spec §3.3). Un scope por tenant: el <c>DbContext</c> de uno no arrastra el tracker del anterior, y un
/// tenant que falla se registra y no frena a los demás.
/// </summary>
internal sealed partial class ServiceContractsReminderWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ServiceContractsOptions> options,
    ILogger<ServiceContractsReminderWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Billing reminder tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Billing reminder run failed for tenant {TenantId}.")]
    private static partial void LogTenantFailed(ILogger logger, Exception exception, Guid tenantId);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop) y el recorrido por tenant, el común (TenantSweep).
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterInterval(nameof(ServiceContractsReminderWorker), TimeSpan.FromMinutes(options.Value.SweepMinutes)),
            RunOnceAsync,
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada por cada tenant con servicios. Interna para que las pruebas la llamen sin el temporizador.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var tenantIds = await ListTenantsAsync(cancellationToken);

        // Las dos guardas son las del recorrido común, sin caché. El procesador conserva su revisión de Active y de módulo, que es más
        // estricta (un conjunto de módulos null bloquea) y que sus pruebas llaman directo.
        await TenantSweep.RunAsync(
            scopeFactory,
            tenantIds,
            tenantId => tenantId,
            TenantSweepGuards.ForModule(TenantModuleKeys.ServiceContracts.Value),
            ProcessTenantAsync,
            (tenantId, exception) => LogTenantFailed(logger, exception, tenantId),
            cancellationToken);
    }

    /// <summary>
    /// Los tenants con algún servicio de cobro: un tenant sin servicios no tiene nada que generar, avisar ni reportar. No se usa
    /// <c>IActiveTenantsQuery</c>, que lista los tenants de un usuario, no los de la plataforma. Que el tenant esté <c>Active</c> y el
    /// módulo prendido lo revisa el procesador.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> ListTenantsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ServiceContractsDbContext>().Services
            .AsNoTracking()
            .Select(service => service.TenantId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    private static async Task<int> ProcessTenantAsync(IServiceProvider services, Guid tenantId, CancellationToken cancellationToken)
    {
        await services.GetRequiredService<IServiceContractsReminderProcessor>().ProcessTenantAsync(tenantId, cancellationToken);
        return 1;
    }
}
