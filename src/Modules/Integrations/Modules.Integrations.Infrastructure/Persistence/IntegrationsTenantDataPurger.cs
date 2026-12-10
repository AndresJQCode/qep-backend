using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Integrations.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 (mensajería) §2.3 y D1: todas las conexiones de la empresa, de cualquier proveedor (WhatsApp, Instagram, Zenvia,
/// Shopify, Siigo, Coordinadora, API externa y claves de IA); borrar una conexión cae en cascada a sus secretos y a sus rutas. Y las
/// instalaciones de Shopify que la empresa inició (<c>shopify_installs.initiated_tenant_id</c>), que guardan tokens cifrados; una iniciada
/// desde Shopify no tiene empresa y no se toca. Revierte la D1 de la rebanada 2, que dejaba bloqueando las conexiones con baja en el
/// proveedor. La baja ante Meta y Shopify (spec 2026-12-10, <c>IntegrationsTenantProviderOffboarding</c>) ya corrió antes, en el
/// procesador de la eliminación, con estos mismos tokens: aquí sólo se destruyen. Lo que un proveedor siga mandando (una baja que falló o
/// una cuenta compartida) lo descarta la guarda de eliminación.
/// </summary>
internal sealed class IntegrationsTenantDataPurger(IntegrationsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "integrations";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("integrations", "connection_routes"),
        new("integrations", "connections"),
        new("integrations", "shopify_installs", "initiated_tenant_id"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // Cascada a connection_secrets y connection_routes.
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM integrations.connections WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM integrations.shopify_installs WHERE initiated_tenant_id = {tenantId}", cancellationToken);
        return rows;
    }
}
