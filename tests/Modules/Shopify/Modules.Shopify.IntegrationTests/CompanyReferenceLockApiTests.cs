using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Infrastructure;
using Modules.Integrations.Application;
using Npgsql;
using static Modules.Shopify.IntegrationTests.ShopifyApiHarness;

namespace Modules.Shopify.IntegrationTests;

/// <summary>
/// Borrar compañías (spec 2026-12-12): asignar la cuenta de cobro de una tienda de Shopify toma el candado compartido de esa
/// compañía y comprueba que exista dentro de su transacción. Aquí el borrado se simula con el candado exclusivo tomado a mano y la
/// fila de <c>companies.companies</c> ya borrada, sin confirmar: la escritura tiene que esperar y, al despertar, ver la compañía
/// borrada.
/// </summary>
public sealed class CompanyReferenceLockApiTests
{
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private static string StoreRoute(Guid tenantId, Guid connectionId) =>
        $"/api/v1/tenants/{tenantId}/shopify/stores/{connectionId}";

    private static JsonObject Body(ShopifyWorld world) => new()
    {
        ["advisorMembershipId"] = world.AdvisorMembershipId,
        ["billingCompanyId"] = world.Company.Id,
        ["billingBankName"] = world.Company.BankName,
        ["billingAccountNumber"] = world.Company.AccountNumber,
        ["billingCurrency"] = "COP",
        ["defaultClassificationId"] = world.ClassificationId,
        ["documentAttributeKey"] = "Documento",
        ["documentTypeAttributeKey"] = "Tipo de documento",
        ["defaultIdentificationType"] = "nit",
    };

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, ShopifyWorld world)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, StoreRoute(world.TenantId, world.ConnectionId))
        {
            Content = JsonContent.Create(Body(world)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        return client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>();

    [Fact]
    public async Task AssigningTheStoreBillingAccountWaitsForTheDeletionAndThenFails()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var world = await ShopifyWorld.ArrangeAsync(lease.Factory, connectionString);
        using var client = CreateClient(
            lease.Factory, world.Tenant.OwnerUserId, world.TenantId, IntegrationsPermissions.ConnectionRead, IntegrationsPermissions.ConnectionManage);
        // Calentamiento: la primera lectura crea la tienda vacía y arma el modelo de EF; sin esto la escritura podría "esperar" por
        // arranque en frío y la prueba pasaría aunque el candado no existiera.
        (await client.GetAsync(StoreRoute(world.TenantId, world.ConnectionId), Ct)).EnsureSuccessStatusCode();
        var (connection, transaction) = await DeleteHoldingExclusiveAsync(connectionString, world.TenantId, world.Company.Id);
        await using var _c = connection;
        await using var _t = transaction;

        var put = PutAsync(client, world);

        Assert.NotSame(put, await Task.WhenAny(put, Task.Delay(NoAnswerWindow, Ct)));
        await transaction.CommitAsync(Ct);

        var response = await put;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("shopify.store.billing_account_not_found", await CodeAsync(response));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(
                connectionString,
                "SELECT count(*) FROM shopify.stores WHERE billing_company_id = @c",
                ("c", world.Company.Id)));
    }

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var world = await ShopifyWorld.ArrangeAsync(lease.Factory, connectionString);
        using var client = CreateClient(
            lease.Factory, world.Tenant.OwnerUserId, world.TenantId, IntegrationsPermissions.ConnectionRead, IntegrationsPermissions.ConnectionManage);
        (await client.GetAsync(StoreRoute(world.TenantId, world.ConnectionId), Ct)).EnsureSuccessStatusCode();

        var response = await PutAsync(client, world);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                connectionString,
                "SELECT count(*) FROM shopify.stores WHERE billing_company_id = @c",
                ("c", world.Company.Id)));
    }
}
