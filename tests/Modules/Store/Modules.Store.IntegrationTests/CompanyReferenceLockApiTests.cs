using System.Net;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Modules.Store.IntegrationTests;

/// <summary>
/// Borrar compañías (spec 2026-12-12): guardar los ajustes de la tienda con la cuenta de cobro de una moneda toma el candado
/// compartido de esa compañía y comprueba que exista dentro de su transacción. Aquí el borrado se simula con el candado exclusivo
/// tomado a mano y la fila de <c>companies.companies</c> ya borrada, sin confirmar: la escritura tiene que esperar y, al despertar,
/// ver la compañía borrada.
/// </summary>
public sealed class CompanyReferenceLockApiTests
{
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static string ConnectionStringOf(StoreSettingsFixture fixture) =>
        fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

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

    // Calentamiento: la primera petición en una fábrica nueva arma el modelo de EF y tarda más que la ventana de espera. Sin esto
    // la escritura podría "esperar" por arranque en frío y la prueba pasaría aunque el candado no existiera.
    private static async Task WarmUpAsync(StoreSettingsFixture fixture) =>
        (await fixture.Admin.GetAsync($"{StoreApiHarness.StoreUrl()}/settings", TestContext.Current.CancellationToken))
        .EnsureSuccessStatusCode();

    [Fact]
    public async Task SavingStoreSettingsWithACurrencyAccountWaitsForTheDeletionAndThenFails()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var connectionString = ConnectionStringOf(fixture);
        await WarmUpAsync(fixture);
        var (connection, transaction) = await DeleteHoldingExclusiveAsync(
            connectionString, StoreSettingsFixture.Tenant, fixture.Company.Id);
        await using var _c = connection;
        await using var _t = transaction;

        var put = fixture.PutAsync(fixture.Body());

        Assert.NotSame(put, await Task.WhenAny(put, Task.Delay(NoAnswerWindow, TestContext.Current.CancellationToken)));
        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        var response = await put;
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("quotation.billing.company_not_found", await StoreSettingsFixture.CodeAsync(response));
        Assert.Equal(0, await CountAsync(
            connectionString, "SELECT count(*) FROM store.store_currencies WHERE billing_company_id = @id", fixture.Company.Id));
    }

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PutAsync(fixture.Body());

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, await CountAsync(
            ConnectionStringOf(fixture),
            "SELECT count(*) FROM store.store_currencies WHERE billing_company_id = @id",
            fixture.Company.Id));
    }
}
