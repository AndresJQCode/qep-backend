using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Modules.Quotations.Application;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Borrar compañías (spec 2026-12-12): quien escribe una cuenta de cobro con compañía toma el candado compartido de esa compañía y
/// comprueba que exista dentro de su transacción. Aquí el borrado se simula con el candado exclusivo tomado a mano y la fila de
/// <c>companies.companies</c> ya borrada, sin confirmar: la escritura tiene que esperar y, al despertar, ver la compañía borrada.
/// </summary>
public sealed class CompanyReferenceLockApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> DeleteHoldingExclusiveAsync(
        string connectionString, Guid tenantId, Guid companyId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var key = CompanyReferenceLock.Protocol.KeyFor(tenantId, companyId);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var delete = new NpgsqlCommand("DELETE FROM companies.companies WHERE id = @id", connection, transaction);
        delete.Parameters.AddWithValue("id", companyId);
        await delete.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return (connection, transaction);
    }

    private static async Task<long> CountAsync(string connectionString, string sql, Guid companyId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", companyId);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    // Calentamiento: la primera petición a un módulo en una fábrica nueva arma su modelo de EF y tarda más que la ventana de
    // espera. Sin esto la escritura podría "esperar" por arranque en frío y la prueba pasaría aunque el candado no existiera.
    private static async Task WarmUpAsync(HttpClient client, string url) =>
        (await client.GetAsync(url, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

    private static async Task<string> CodeOfAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return problem.GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task CreatingAQuotationWithABillingAccountWaitsForTheDeletionAndThenFails()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        await WarmUpAsync(client, QuotationsUrl(tenantId));
        var (connection, transaction) = await DeleteHoldingExclusiveAsync(connectionString, tenantId, billing.CompanyId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            new CreateQuotationRequest(
                customerId, TodayInBogota().AddDays(30), null, null, null,
                new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency)),
            TestContext.Current.CancellationToken);

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, TestContext.Current.CancellationToken)));
        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        var response = await post;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("quotation.billing.company_not_found", await CodeOfAsync(response));
        Assert.Equal(0, await CountAsync(
            connectionString, "SELECT count(*) FROM quotations.quotations WHERE billing_company_id = @id", billing.CompanyId));
    }

    [Fact]
    public async Task CreatingAManualOrderWithABillingAccountWaitsForTheDeletionAndThenFails()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var request = new CreateOrderRequest(
            customerId, "Transferencia", "Pedido de mostrador", false, null, null,
            new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
            [new OrderEditItemRequest(productId, 3m)], []);
        await WarmUpAsync(client, $"/api/v1/tenants/{tenantId}/orders");
        var (connection, transaction) = await DeleteHoldingExclusiveAsync(connectionString, tenantId, billing.CompanyId);
        await using var _c = connection;
        await using var _t = transaction;

        var post = client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders", request, TestContext.Current.CancellationToken);

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, TestContext.Current.CancellationToken)));
        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        var response = await post;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("quotation.billing.company_not_found", await CodeOfAsync(response));
        Assert.Equal(0, await CountAsync(
            connectionString, "SELECT count(*) FROM quotations.orders WHERE billing_company_id = @id", billing.CompanyId));
    }

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);

        var response = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            new CreateQuotationRequest(
                customerId, TodayInBogota().AddDays(30), null, null, null,
                new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}
