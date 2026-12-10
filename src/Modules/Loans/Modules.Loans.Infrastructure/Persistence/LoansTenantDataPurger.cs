using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Loans.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-10 §2.3 (rebanada 4): todo lo que Préstamos guarda de la empresa. Los préstamos se llevan en cascada sus abonos a
/// capital y sus cuotas, y las cuotas sus tramos (sin <c>tenant_id</c>). Los borrados de abonos y cuotas por <c>tenant_id</c> después
/// son la red para una fila que hubiera perdido su préstamo. Préstamos no guarda objetos en R2.
/// </summary>
internal sealed class LoansTenantDataPurger(LoansDbContext dbContext) : ITenantDataPurger
{
    public string Source => "loans";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("loans", "capital_payments"),
        new("loans", "installments"),
        new("loans", "loans"),
        new("loans", "tenant_runs"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Préstamos.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Cascada a capital_payments e installments (→ installment_segments).
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM loans.loans WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM loans.capital_payments WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM loans.installments WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM loans.tenant_runs WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
