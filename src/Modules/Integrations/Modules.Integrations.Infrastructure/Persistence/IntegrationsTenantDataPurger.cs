using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Integrations.Domain;

namespace Modules.Integrations.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y D1: sólo las conexiones de <c>siigo</c> y <c>coordinadora</c>, que son las que la facturación y las guías
/// de esta rebanada exigen. Las de WhatsApp, Instagram, Zenvia, Shopify, API externa y claves de IA se quedan: tienen una baja en el
/// proveedor que no es de esta rebanada (por ejemplo, un número registrado en Meta), y mientras existan la eliminación sigue
/// respondiendo <c>deletion_unsupported_data</c> (condición parcial de <c>TenantDeletionPendingData</c>). Borrar una conexión cae en
/// cascada a sus secretos y a sus rutas.
/// </summary>
internal sealed class IntegrationsTenantDataPurger(IntegrationsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "integrations";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("integrations", "connection_routes"),
        new("integrations", "connections"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM integrations.connections
            WHERE tenant_id = {tenantId}
              AND provider_key IN ({IntegrationProviders.Siigo.Key}, {IntegrationProviders.Coordinadora.Key})
            """,
            cancellationToken);
}
