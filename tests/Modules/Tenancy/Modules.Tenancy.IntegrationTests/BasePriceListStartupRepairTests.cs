using System.Net;
using Bootstrapper;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;
using Npgsql;
using Qep.Testing;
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

    // Tarjeta 622: la lista de tenants se lee una vez, y una eliminación pedida entre esa lectura y la provisión del tenant no la
    // excluye. Host propio: la eliminación se pide por el agregado, sin el worker que la purgaría, y a mitad del recorrido.
    [Fact]
    public async Task ATenantWhoseDeletionIsRequestedDuringTheRepairIsLeftUntouched()
    {
        await using var database = await StartDatabaseAsync();
        var afterListing = new List<Func<Task>>();
        using var factory = new TenantModulesApiTests.QepApiFactory(
            database.GetConnectionString(),
            testServices: services =>
            {
                TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                var original = services.Single(descriptor => descriptor.ServiceType == typeof(IStartupSeedTenantSource));
                services.Remove(original);
                services.Add(new ServiceDescriptor(
                    typeof(IStartupSeedTenantSource),
                    provider => new AfterListingSource(
                        (IStartupSeedTenantSource)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!),
                        afterListing),
                    original.Lifetime));
            });
        var deleted = await InsertTenantAsync(factory, [TenantModuleKeys.Catalog, TenantModuleKeys.Wholesale]);
        var kept = await InsertTenantAsync(factory, [TenantModuleKeys.Catalog, TenantModuleKeys.Wholesale]);
        Assert.Empty(await ListPriceListsAsync(factory, deleted));
        afterListing.Add(() => TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, deleted));

        await factory.Services.SeedBasePriceListsAsync(Ct);

        var connectionString = database.GetConnectionString();
        Assert.Equal(0, await CountAsync(connectionString, $"SELECT count(*) FROM catalog.price_lists WHERE tenant_id = '{deleted}'"));
        Assert.Equal(0, await CountAsync(connectionString, $"SELECT count(*) FROM catalog.base_price_list_seeds WHERE tenant_id = '{deleted}'"));
        Assert.Equal(0, await AuditCountAsync(connectionString, deleted));
        // El otro tenant sí se repara: demuestra que el recorrido corrió y que la prueba mira lo que debe.
        Assert.Equal(1, await CountAsync(connectionString, $"SELECT count(*) FROM catalog.price_lists WHERE tenant_id = '{kept}'"));
        Assert.Equal(1, await CountAsync(connectionString, $"SELECT count(*) FROM catalog.base_price_list_seeds WHERE tenant_id = '{kept}'"));
        Assert.True(await AuditCountAsync(connectionString, kept) >= 1);
    }

    private static Task<long> AuditCountAsync(string connectionString, Guid tenantId) =>
        CountAsync(
            connectionString,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'platform.audit.recorded.v1' "
            + $"AND payload::text LIKE '%{tenantId}%'");

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>La fuente real; después de listar los tenants, corre lo que la prueba armó (la eliminación pedida a mitad).</summary>
    private sealed class AfterListingSource(IStartupSeedTenantSource inner, List<Func<Task>> afterListing) : IStartupSeedTenantSource
    {
        public Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
            inner.ListTenantIdsAsync(cancellationToken);

        public async Task<IReadOnlyCollection<Guid>> ListTenantIdsWithModuleAsync(
            TenantModuleKey moduleKey, CancellationToken cancellationToken)
        {
            var ids = await inner.ListTenantIdsWithModuleAsync(moduleKey, cancellationToken);
            foreach (var action in afterListing.ToList())
            {
                await action();
            }

            return ids;
        }
    }
}
