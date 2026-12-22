using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Loans.Application;
using Modules.Loans.Domain;
using Modules.Loans.Infrastructure.Persistence;
using Modules.Tenancy.Domain;

namespace Modules.Loans.Infrastructure.Generation;

/// <summary>
/// Despierta cada <c>Loans:SweepMinutes</c> (copia de <c>ServiceContractsReminderWorker</c>) y corre la generación diaria de cada
/// tenant con préstamos activos y capital pendiente. Un scope por tenant: el <c>DbContext</c> de uno no arrastra el tracker del
/// anterior, y un tenant que falla se registra y no frena a los demás.
/// </summary>
internal sealed partial class LoansGenerationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<LoansOptions> options,
    ILogger<LoansGenerationWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Loan generation tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Loan generation run failed for tenant {TenantId}.")]
    private static partial void LogTenantFailed(ILogger logger, Exception exception, Guid tenantId);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop) y el recorrido por tenant, el común (TenantSweep).
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterInterval(nameof(LoansGenerationWorker), TimeSpan.FromMinutes(options.Value.SweepMinutes)),
            RunOnceAsync,
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>Una pasada por cada tenant con préstamos. Interna para que las pruebas la llamen sin el temporizador.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var tenantIds = await ListTenantsAsync(cancellationToken);

        // Las dos guardas son las del recorrido común, sin caché. El procesador conserva su revisión de Active y de módulo, que es más
        // estricta (un conjunto de módulos null bloquea) y que sus pruebas llaman directo.
        await TenantSweep.RunAsync(
            scopeFactory,
            tenantIds,
            tenantId => tenantId,
            TenantSweepGuards.ForModule(TenantModuleKeys.Loans.Value),
            ProcessTenantAsync,
            (tenantId, exception) => LogTenantFailed(logger, exception, tenantId),
            cancellationToken);
    }

    /// <summary>
    /// Los tenants con algún préstamo activo y con capital pendiente: sin eso no hay período que convertir en cuota. Que el tenant
    /// esté <c>Active</c> y el módulo prendido lo revisa el procesador.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> ListTenantsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LoansDbContext>().Loans
            .AsNoTracking()
            .Where(loan => loan.Status == LoanStatus.Active && loan.OutstandingPrincipal > 0)
            .Select(loan => loan.TenantId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    private static async Task<int> ProcessTenantAsync(IServiceProvider services, Guid tenantId, CancellationToken cancellationToken)
    {
        await services.GetRequiredService<ILoansGenerationProcessor>().ProcessTenantAsync(tenantId, cancellationToken);
        return 1;
    }
}
