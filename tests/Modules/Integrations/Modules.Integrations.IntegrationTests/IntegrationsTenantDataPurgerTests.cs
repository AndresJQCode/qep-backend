using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Npgsql;
using static Modules.Integrations.IntegrationTests.IntegrationsApiHarness;

namespace Modules.Integrations.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y D1: el purgador de Integrations borra sólo las conexiones de Siigo y de Coordinadora de la empresa (con sus
/// secretos), deja las demás (la baja del proveedor no es de esta rebanada) y no toca las de otra empresa.
/// </summary>
public sealed class IntegrationsTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlySiigoAndCoordinadoraConnectionsArePurged()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        var witnessId = Guid.CreateVersion7();
        var siigo = await SeedProviderConnectionAsync(factory, tenantId, IntegrationProviders.Siigo);
        var coordinadora = await SeedProviderConnectionAsync(factory, tenantId, IntegrationProviders.Coordinadora);
        var whatsApp = await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", phoneNumberId: "111", wabaId: "222");
        var witnessSiigo = await SeedProviderConnectionAsync(factory, witnessId, IntegrationProviders.Siigo);
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "integrations");
        Assert.Equal(3L, await CountConnectionsAsync(connectionString, tenantId));

        var purged = await purger.PurgeAsync(tenantId, Ct);

        Assert.Equal(2, purged);
        Assert.Equal([whatsApp], await ConnectionIdsAsync(connectionString, tenantId));
        // Los secretos de las conexiones borradas se fueron con ellas (cascada); la ruta de WhatsApp sigue.
        Assert.Equal(0L, await SecretsOfAsync(connectionString, siigo, coordinadora));
        Assert.Equal(1L, await ScalarAsync<long>(
            connectionString, "SELECT count(*) FROM integrations.connection_routes WHERE tenant_id = @tenantId", ("tenantId", tenantId)));
        Assert.Equal([witnessSiigo], await ConnectionIdsAsync(connectionString, witnessId));
        Assert.Equal(0, await purger.PurgeAsync(tenantId, Ct));
    }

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
            siigo ? "Siigo principal" : "Coordinadora principal",
            siigo
                ? new Dictionary<string, string> { [SiigoFieldKeys.Username] = "api@siigo-test.example.co" }
                : new Dictionary<string, string>
                {
                    [CoordinadoraFieldKeys.Nit] = "900123456",
                    [CoordinadoraFieldKeys.ClientId] = "12345",
                    [CoordinadoraFieldKeys.GuidesUser] = "guias.test",
                },
            siigo
                ? new Dictionary<string, string> { [SiigoFieldKeys.AccessKey] = "siigo-access-key-sentinel" }
                : new Dictionary<string, string>
                {
                    [CoordinadoraFieldKeys.ApiKey] = "coordinadora-apikey-sentinel",
                    [CoordinadoraFieldKeys.ApiPassword] = "coordinadora-ags-password-sentinel",
                    [CoordinadoraFieldKeys.GuidesPassword] = "coordinadora-guides-password-sentinel",
                },
            protector.Protect,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
        return connection.Id;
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
}
