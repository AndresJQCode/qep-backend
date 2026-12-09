using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>El adaptador lee por nombre tablas de otros módulos: sólo contra el esquema migrado se sabe que existen.</summary>
public sealed class TenantDeletionPendingDataTests
{
    [Fact]
    public async Task TheRealAdapterFindsAPendingRowAgainstTheMigratedSchema()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (tenantId, ownerId) = await RegisterAsync(factory);

        // Una empresa recién creada no tiene nada pendiente. Corre cada conteo y cada EXISTS contra las tablas reales.
        Assert.Equal(TenantDataCounts.Zero, await CountAsync(factory, tenantId));
        Assert.Empty(await FindAsync(factory, tenantId));

        using var client = StubClient(factory, ownerId, tenantId, "customers.customer.manage");
        await CreateCustomerAsync(client, tenantId);

        Assert.Equal(TenantDataCounts.Zero with { Customers = 1 }, await CountAsync(factory, tenantId));
        // Crear un cliente también mueve el consecutivo del CUC.
        Assert.Equal(
            ["customers.cuc_counters.tenant_id", "customers.customers.tenant_id"], await FindAsync(factory, tenantId));
    }

    private static async Task<TenantDataCounts> CountAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITenantPendingData>()
            .CountAsync(tenantId, TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<string>> FindAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITenantPendingData>()
            .FindTablesWithDataAsync(tenantId, TestContext.Current.CancellationToken);
    }

    internal static async Task CreateCustomerAsync(HttpClient client, Guid tenantId)
    {
        var departments = await client.GetFromJsonAsync<List<IdPayload>>("/api/v1/departments", TestContext.Current.CancellationToken);
        var cities = await client.GetFromJsonAsync<List<IdPayload>>(
            $"/api/v1/cities?departmentId={departments![0].Id}", TestContext.Current.CancellationToken);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers",
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.123.456-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                cityId = cities![0].Id,
                classificationId = (Guid?)null,
                withRetention = false,
                vatSurplus = false,
            },
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private sealed record IdPayload(Guid Id);
}
