using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Invoicing.Infrastructure.Persistence;

/// <summary>Todo lo que Facturación electrónica guarda de la empresa (el tenant que se elimina): las asignaciones de cada empresa a su
/// proveedor. Ninguna fila guarda objetos en R2.</summary>
internal sealed class InvoicingTenantDataPurger(InvoicingDbContext dbContext) : ITenantDataPurger
{
    public string Source => "invoicing";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("invoicing", "company_providers"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Facturación electrónica.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync($"DELETE FROM invoicing.company_providers WHERE tenant_id = {tenantId}", cancellationToken);
}
