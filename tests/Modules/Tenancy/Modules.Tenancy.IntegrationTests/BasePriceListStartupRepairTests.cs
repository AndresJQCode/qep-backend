using System.Net;
using Modules.Tenancy.Domain;
using static Modules.Tenancy.IntegrationTests.RoleTemplateTestSupport;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-12-22 (tarjeta 596), criterio (B): el arranque le crea «Lista base» al tenant con <c>wholesale</c> que quedó sin ella
/// (un pod viejo lo prendió después de la migración), y no revive la que el tenant borró a propósito.
/// </summary>
/// <remarks>
/// Host propio, fuera del pool: prueban el arranque, con dos hosts seguidos sobre la misma base.
/// </remarks>
public sealed class BasePriceListStartupRepairTests
{
    [Fact]
    public async Task ATenantTurnedOnByAnOldPodGetsTheBaseListAtTheNextStartup()
    {
        await using var database = await StartDatabaseAsync();
        Guid wholesaleTenant;
        Guid catalogOnlyTenant;
        using (var first = new RoleTemplatesFactory(database.GetConnectionString()))
        {
            // El primer arranque ya pasó cuando se inserta: el tenant nace sin gancho, sin lista y sin marca, como el que prende un
            // pod viejo en pleno despliegue.
            wholesaleTenant = await InsertTenantAsync(first, [TenantModuleKeys.Catalog, TenantModuleKeys.Wholesale]);
            catalogOnlyTenant = await InsertTenantAsync(first, [TenantModuleKeys.Catalog]);
            Assert.Empty(await ListPriceListsAsync(first, wholesaleTenant));
        }

        using var second = new RoleTemplatesFactory(database.GetConnectionString());

        var list = Assert.Single(await ListPriceListsAsync(second, wholesaleTenant));
        Assert.Equal(("Lista base", 0m), (list.Name, list.AdjustmentPercent));
        Assert.Empty(await ListPriceListsAsync(second, catalogOnlyTenant));
    }

    // Nace en verde: sin reparador no hay nada que revivir. Su RED es quitar las dos comprobaciones de la marca.
    [Fact]
    public async Task ABaseListDeletedByTheTenantIsNotRevivedAtTheNextStartup()
    {
        await using var database = await StartDatabaseAsync();
        Guid tenantId;
        using (var first = new RoleTemplatesFactory(database.GetConnectionString()))
        {
            var tenant = await RegisterAsync(first);
            tenantId = tenant.TenantId;
            await ChangeModuleAsync(first, tenant, "wholesale", "active");
            var list = Assert.Single(await ListPriceListsAsync(first, tenantId));
            using var client = StubClient(first, Guid.CreateVersion7(), tenantId, "catalog.price_list.manage");
            using var request = new HttpRequestMessage(
                HttpMethod.Delete, $"/api/v1/tenants/{tenantId}/catalog/price-lists/{list.Id}");
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{list.Version}\"");
            Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(request, Ct)).StatusCode);
            Assert.Empty(await ListPriceListsAsync(first, tenantId));
        }

        using var second = new RoleTemplatesFactory(database.GetConnectionString());

        Assert.Empty(await ListPriceListsAsync(second, tenantId));
    }
}
