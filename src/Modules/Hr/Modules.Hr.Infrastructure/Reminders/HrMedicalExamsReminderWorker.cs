using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Hr.Application.BirthdayNotices;
using Modules.Hr.Application.MedicalExams;
using Modules.Hr.Infrastructure.Persistence;
using Modules.Tenancy.Domain;

namespace Modules.Hr.Infrastructure.Reminders;

/// <summary>
/// Wakes up every <c>Hr:SweepMinutes</c> (same shape as <c>ServiceContractsReminderWorker</c>) and runs the daily run of every tenant
/// with employees (spec 2026-11-23 §9.1). One scope per tenant: the <c>DbContext</c> of one does not drag the tracker of the previous
/// one, and a tenant that fails is logged and does not stop the rest. Whether the tenant is active, has the module and has already
/// run today is decided by the processor.
/// </summary>
internal sealed partial class HrMedicalExamsReminderWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<HrOptions> options,
    ILogger<HrMedicalExamsReminderWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Medical exams reminder tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Medical exams reminder run failed for tenant {TenantId}.")]
    private static partial void LogTenantFailed(ILogger logger, Exception exception, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Birthday notices run failed for tenant {TenantId}.")]
    private static partial void LogBirthdaysFailed(ILogger logger, Exception exception, Guid tenantId);

    // Card 594: the loop is the shared one (PeriodicLoop) and so is the sweep by tenant (TenantSweep).
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterInterval(nameof(HrMedicalExamsReminderWorker), TimeSpan.FromMinutes(options.Value.SweepMinutes)),
            RunOnceAsync,
            exception => LogTickFailed(logger, exception),
            stoppingToken);

    /// <summary>One pass over every tenant with employees. Internal so the tests call it without the timer.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var tenantIds = await ListTenantsAsync(cancellationToken);

        // The two guards are the ones of the shared sweep, with no cache. The processors keep their own check of Active and of the
        // module, which is stricter (a null module set blocks) and which their tests call directly.
        await TenantSweep.RunAsync(
            scopeFactory,
            tenantIds,
            tenantId => tenantId,
            TenantSweepGuards.ForModule(TenantModuleKeys.Hr.Value),
            async (_, tenantId, token) =>
            {
                // Two runs per tenant, each in its own scope, isolation and log: a failure in one never stops the other.
                var runs = await ProcessTenantAsync(tenantId, token);
                return runs + await ProcessBirthdaysAsync(tenantId, token);
            },
            (tenantId, exception) => LogTenantFailed(logger, exception, tenantId),
            cancellationToken);
    }

    // The tenants with some employee: one without employees has nothing to announce.
    private async Task<IReadOnlyList<Guid>> ListTenantsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HrDbContext>().Employees
            .AsNoTracking()
            .Select(employee => employee.TenantId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    // The birthday run of the same tenant (spec 2026-11-26 §5.2), in its own scope and try/catch: a failure in one run never stops
    // the other. A tenant without a birthday setting exits at its first query. Returns 1 if it ran, 0 if it failed.
    private async Task<int> ProcessBirthdaysAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IHrBirthdayNoticesProcessor>().ProcessTenantAsync(tenantId, cancellationToken);
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogBirthdaysFailed(logger, exception, tenantId);
            return 0;
        }
    }

    private async Task<int> ProcessTenantAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IHrMedicalExamsReminderProcessor>().ProcessTenantAsync(tenantId, cancellationToken);
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogTenantFailed(logger, exception, tenantId);
            return 0;
        }
    }
}
