using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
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

        // Un módulo que sigue pendiente hasta la rebanada 4: sus filas se encuentran pero no se cuentan.
        await EnableAsync(factory, tenantId, TenantModuleKeys.Hr);
        using var client = StubClient(factory, ownerId, tenantId, "hr.settings.manage", "hr.employee.read");
        await CreateAreaAsync(client, tenantId);

        Assert.Equal(TenantDataCounts.Zero, await CountAsync(factory, tenantId));
        Assert.Equal(["hr.areas.tenant_id"], await FindAsync(factory, tenantId));
    }

    // Spec 2026-12-09 D1: una conexión de Siigo o de Coordinadora la borra su purgador; cualquier otra tiene una baja en el proveedor que
    // no es de esta rebanada, y mientras exista la empresa sigue bloqueada.
    [Fact]
    public async Task ASiigoConnectionNoLongerBlocks()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var protectedHost = WithSecretProtection(factory);

        await AddConnectionAsync(protectedHost, tenantId, IntegrationProviders.Siigo);

        Assert.Empty(await FindAsync(factory, tenantId));
    }

    [Fact]
    public async Task AConnectionOfAnotherProviderStillBlocks()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var protectedHost = WithSecretProtection(factory);
        await AddConnectionAsync(protectedHost, tenantId, IntegrationProviders.Siigo);

        await AddConnectionAsync(protectedHost, tenantId, IntegrationProviders.Zenvia);

        Assert.Equal(
            ["integrations.connections.tenant_id (provider_key fuera de siigo y coordinadora)"],
            await FindAsync(factory, tenantId));
    }

    /// <summary>El mismo host con una llave para cifrar los secretos de la conexión (calculada, no escrita: bytes 0 a 31).</summary>
    private static WebApplicationFactory<Program> WithSecretProtection(QepApiFactory factory) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Integrations:SecretProtection:ActiveKeyId", "test");
            builder.UseSetting(
                "Integrations:SecretProtection:Keys:test",
                Convert.ToBase64String(Enumerable.Range(0, 32).Select(index => (byte)index).ToArray()));
            builder.UseSetting("Integrations:SecretProtection:Keys:k1", string.Empty);
        });

    /// <summary>Una conexión escrita por el repositorio de Integrations, sin red ni pruebas contra el proveedor.</summary>
    private static async Task AddConnectionAsync(
        WebApplicationFactory<Program> host, Guid tenantId, IntegrationProvider provider)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var siigo = provider == IntegrationProviders.Siigo;
        var connection = IntegrationConnection.Create(
            provider,
            tenantId,
            siigo ? "Siigo principal" : "Zenvia principal",
            siigo
                ? new Dictionary<string, string> { [SiigoFieldKeys.Username] = "api@siigo-test.example.co" }
                : new Dictionary<string, string>
                {
                    [ZenviaFieldKeys.FromNumber] = "573001234567",
                    [ZenviaFieldKeys.TemplateId] = "d0e79149-ed61-4784-9883-d86807f46ce5",
                },
            siigo
                ? new Dictionary<string, string> { [SiigoFieldKeys.AccessKey] = "siigo-access-key-sentinel" }
                : new Dictionary<string, string> { [ZenviaFieldKeys.ApiToken] = "zenvia-token-sentinel" },
            scope.ServiceProvider.GetRequiredService<ISecretProtector>().Protect,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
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

    /// <summary>Siembra una fila de un módulo que todavía no tiene purgador (RRHH, rebanada 4).</summary>
    internal static async Task CreateAreaAsync(HttpClient client, Guid tenantId)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/hr/areas", new { name = "Operación" }, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    internal static async Task<Guid> CreateCustomerAsync(HttpClient client, Guid tenantId)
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
        return (await response.Content.ReadFromJsonAsync<IdPayload>(TestContext.Current.CancellationToken))!.Id;
    }

    private sealed record IdPayload(Guid Id);
}
