using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.ServiceContracts.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4): todo lo que Contratos de servicio guarda de la empresa, en el esquema <c>billing</c>. La única
/// FK del esquema es la de <c>reminder_steps</c> a su mensaje (cascada), así que los mensajes van primero y el resto en cualquier
/// orden. El esquema no guarda archivos ni objetos en R2.
/// </summary>
internal sealed class ServiceContractsTenantDataPurger(ServiceContractsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "service_contracts";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("billing", "charges"),
        new("billing", "customer_messages"),
        new("billing", "customer_profiles"),
        new("billing", "daily_digests"),
        new("billing", "ipc_rates"),
        new("billing", "reminder_steps"),
        new("billing", "service_price_changes"),
        new("billing", "service_price_schedules"),
        new("billing", "services"),
        new("billing", "settings"),
        new("billing", "tenant_runs"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Contratos de servicio.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Cascada a reminder_steps.
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.customer_messages WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.reminder_steps WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.charges WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.service_price_changes WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.service_price_schedules WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.services WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.customer_profiles WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.ipc_rates WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.daily_digests WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.settings WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM billing.tenant_runs WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
