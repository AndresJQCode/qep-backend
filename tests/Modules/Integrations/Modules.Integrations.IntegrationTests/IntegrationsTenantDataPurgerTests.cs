using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Application;
using Modules.Integrations.Application.Shopify;
using Modules.Integrations.Domain;
using Npgsql;
using static Modules.Integrations.IntegrationTests.IntegrationsApiHarness;

namespace Modules.Integrations.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 (mensajería) §2.3 y D1: el purgador de Integrations borra todas las conexiones de la empresa, de cualquier proveedor (con
/// sus secretos y sus rutas), y las instalaciones de Shopify que ella inició, que guardan tokens cifrados. No toca las de otra empresa ni
/// una instalación iniciada desde Shopify, que todavía no es de nadie.
/// </summary>
public sealed class IntegrationsTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryConnectionOfTheTenantIsPurged()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        var witnessId = Guid.CreateVersion7();
        var siigo = await SeedProviderConnectionAsync(factory, tenantId, IntegrationProviders.Siigo);
        var whatsApp = await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", phoneNumberId: "111", wabaId: "222");
        var zenvia = await SeedProviderConnectionAsync(factory, tenantId, IntegrationProviders.Zenvia);
        var witnessSiigo = await SeedProviderConnectionAsync(factory, witnessId, IntegrationProviders.Siigo);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        Assert.Equal(3, (await ConnectionIdsAsync(connectionString, tenantId)).Count);
        Assert.Equal(1L, await RoutesOfAsync(connectionString, tenantId));

        var purged = await purger.PurgeAsync(tenantId, Ct);

        Assert.Equal(3, purged);
        Assert.Empty(await ConnectionIdsAsync(connectionString, tenantId));
        // Los secretos y las rutas se fueron con sus conexiones (cascada).
        Assert.Equal(0L, await SecretsOfAsync(connectionString, siigo, whatsApp, zenvia));
        Assert.Equal(0L, await RoutesOfAsync(connectionString, tenantId));
        Assert.Equal([witnessSiigo], await ConnectionIdsAsync(connectionString, witnessId));
        Assert.Equal(1L, await SecretsOfAsync(connectionString, witnessSiigo));
        Assert.Equal(0, await purger.PurgeAsync(tenantId, Ct));
    }

    [Fact]
    public async Task AnInstallStartedByTheTenantIsPurged()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        var fromTheTenant = await SeedInstallAsync(factory, "tienda-de-la-empresa.myshopify.com", tenantId);
        var fromShopify = await SeedInstallAsync(factory, "tienda-sin-empresa.myshopify.com", null);
        using var scope = factory.Services.CreateScope();

        var purged = await PurgerOf(scope).PurgeAsync(tenantId, Ct);

        Assert.Equal(1, purged);
        Assert.Equal(0L, await InstallsAsync(connectionString, fromTheTenant));
        Assert.Equal(1L, await InstallsAsync(connectionString, fromShopify));
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "integrations");

    /// <summary>Una conexión de un proveedor sin pruebas ni red, escrita por el repositorio del host.</summary>
    private static async Task<Guid> SeedProviderConnectionAsync(
        WebApplicationFactory<Program> host, Guid tenantId, IntegrationProvider provider)
    {
        using var scope = host.Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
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
            protector.Protect,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
        return connection.Id;
    }

    /// <summary>Una instalación de Shopify ya canjeada, por el repositorio del host (como <c>IntegrationsPersistenceTests</c>): iniciada desde
    /// QEP si trae la empresa, desde Shopify si no.</summary>
    private static async Task<Guid> SeedInstallAsync(WebApplicationFactory<Program> host, string shopDomain, Guid? tenantId)
    {
        var now = DateTimeOffset.UtcNow;
        var install = ShopifyInstall.Start(
            Guid.CreateVersion7(), shopDomain, Convert.ToBase64String(Guid.NewGuid().ToByteArray()).TrimEnd('='), "https://qep.qcode.co/shopify/callback",
            tenantId, tenantId is null ? null : Guid.CreateVersion7(), now);
        install.MarkExchanged(
            "12345678", "Mi Tienda", "read_orders", new ProtectedSecret("test", [1]), new ProtectedSecret("test", [2]),
            now.AddHours(1), now.AddDays(90), now);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IShopifyInstallRepository>().Add(install);
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
        return install.Id;
    }

    private static async Task<List<Guid>> ConnectionIdsAsync(string connectionString, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT id FROM integrations.connections WHERE tenant_id = @tenant", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static async Task<long> SecretsOfAsync(string connectionString, params Guid[] connectionIds)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM integrations.connection_secrets WHERE connection_id = ANY(@ids)", connection);
        command.Parameters.AddWithValue("ids", connectionIds);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static Task<long> RoutesOfAsync(string connectionString, Guid tenantId) =>
        ScalarAsync<long>(
            connectionString, "SELECT count(*) FROM integrations.connection_routes WHERE tenant_id = @tenantId", ("tenantId", tenantId));

    private static Task<long> InstallsAsync(string connectionString, Guid installId) =>
        ScalarAsync<long>(connectionString, "SELECT count(*) FROM integrations.shopify_installs WHERE id = @id", ("id", installId));
}
