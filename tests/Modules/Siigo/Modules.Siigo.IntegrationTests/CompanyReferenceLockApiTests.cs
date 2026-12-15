using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Modules.Siigo.Application;
using Npgsql;
using static Modules.Siigo.IntegrationTests.SiigoApiHarness;

namespace Modules.Siigo.IntegrationTests;

/// <summary>
/// Borrar compañías (spec 2026-12-12): asignar la compañía de la configuración de Siigo toma el candado compartido de esa compañía y
/// comprueba que exista dentro de su transacción. Aquí el borrado se simula con el candado exclusivo tomado a mano y la fila de
/// <c>companies.companies</c> ya borrada, sin confirmar: la escritura tiene que esperar y, al despertar, ver la compañía borrada.
/// </summary>
public sealed class CompanyReferenceLockApiTests
{
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string SettingsRoute(Guid tenantId, Guid connectionId, string step = "settings") =>
        $"/api/v1/tenants/{tenantId}/siigo/connections/{connectionId}/{step}";

    private static HttpClient Manager(WebApplicationFactory<Program> factory, RegisteredTenant tenant) =>
        CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, [SiigoPermissions.SettingsManage, .. SeedPermissions]);

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string route, object body, string ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, route) { Content = JsonContent.Create(body) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue(ifMatch));
        return await client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>();

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> DeleteHoldingExclusiveAsync(
        string connectionString, Guid tenantId, Guid companyId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        var key = CompanyReferenceLock.Protocol.KeyFor(tenantId, companyId);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var delete = new NpgsqlCommand("DELETE FROM companies.companies WHERE id = @id", connection, transaction);
        delete.Parameters.AddWithValue("id", companyId);
        await delete.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    private static async Task<(WebApplicationFactory<Program> Factory, RegisteredTenant Tenant, Guid ConnectionId, string ConnectionString)>
        ArrangeAsync(TestDatabase database)
    {
        var connectionString = database.GetConnectionString();
        var factory = FactoryFor(connectionString, new FakeSiigoApi());
        var tenant = await RegisterTenantAsync(factory);
        await EnableSiigoAsync(connectionString, tenant.TenantId);
        var connectionId = await LinkSiigoConnectionAsync(factory, tenant.TenantId, "Siigo principal");
        return (factory, tenant, connectionId, connectionString);
    }

    [Fact]
    public async Task AssigningTheSiigoCompanyWaitsForTheDeletionAndThenFails()
    {
        await using var lease = await RentAsync();
        var (factory, tenant, connectionId, connectionString) = await ArrangeAsync(lease.Database);
        using var _f = factory;
        using var client = Manager(factory, tenant);
        var company = await CreateCompanyAsync(client, tenant.TenantId);
        // Calentamiento: la primera lectura crea la configuración vacía y arma el modelo de EF; sin esto la escritura podría
        // "esperar" por arranque en frío y la prueba pasaría aunque el candado no existiera.
        (await client.GetAsync(SettingsRoute(tenant.TenantId, connectionId), Ct)).EnsureSuccessStatusCode();
        var (connection, transaction) = await DeleteHoldingExclusiveAsync(connectionString, tenant.TenantId, company.Id);
        await using var _c = connection;
        await using var _t = transaction;

        var put = PutAsync(client, SettingsRoute(tenant.TenantId, connectionId, "company"), new { companyId = company.Id }, "\"0\"");

        Assert.NotSame(put, await Task.WhenAny(put, Task.Delay(NoAnswerWindow, Ct)));
        await transaction.CommitAsync(Ct);

        var response = await put;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("siigo.settings.company_invalid", await CodeAsync(response));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                connectionString, "SELECT count(*) FROM siigo.settings WHERE company_id = @id", ("id", company.Id)));
    }

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        await using var lease = await RentAsync();
        var (factory, tenant, connectionId, connectionString) = await ArrangeAsync(lease.Database);
        using var _f = factory;
        using var client = Manager(factory, tenant);
        var company = await CreateCompanyAsync(client, tenant.TenantId);
        (await client.GetAsync(SettingsRoute(tenant.TenantId, connectionId), Ct)).EnsureSuccessStatusCode();

        var response = await PutAsync(
            client, SettingsRoute(tenant.TenantId, connectionId, "company"), new { companyId = company.Id }, "\"0\"");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                connectionString, "SELECT count(*) FROM siigo.settings WHERE company_id = @id", ("id", company.Id)));
    }
}
