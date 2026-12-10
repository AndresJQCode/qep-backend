using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Suppliers.Application;
using Modules.Suppliers.Domain;
using Modules.Suppliers.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Suppliers.IntegrationTests.SuppliersApiHarness;

namespace Modules.Suppliers.IntegrationTests;

/// <summary>
/// Spec 2026-12-08: eliminar un proveedor sin órdenes de compra y sin vínculo. Los rechazos por órdenes de compra, con órdenes
/// reales, están en <c>Modules.Purchases.IntegrationTests.DeleteSupplierApiTests</c>.
/// </summary>
public sealed class SupplierDeleteApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ASupplierWithoutOrdersIsDeletedWithItsAccountsAndContacts()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        // ValidBody trae dos cuentas y dos contactos.
        var created = await CreateSupplierAsync(client);
        var connectionString = database.GetConnectionString();
        Assert.True(created.CanDelete);
        Assert.True((await GetAsync(client, created.Id)).CanDelete);
        Assert.Equal((1L, 2L, 2L), await RowsAsync(connectionString, created.Id));

        var response = await client.DeleteAsync($"{SuppliersUrl()}/{created.Id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{SuppliersUrl()}/{created.Id}", Ct)).StatusCode);
        Assert.Equal((0L, 0L, 0L), await RowsAsync(connectionString, created.Id));
        Assert.Equal(1, await AuditCountAsync(connectionString, "suppliers.supplier.deleted", created.Id));
    }

    [Fact]
    public async Task ALinkedSupplierIs409LinkedAndNothingChanges()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var linkedId = await SeedLinkedSupplierAsync(factory, await EnsureCityIdAsync(client));
        var connectionString = database.GetConnectionString();
        Assert.False((await GetAsync(client, linkedId)).CanDelete);

        var response = await client.DeleteAsync($"{SuppliersUrl()}/{linkedId}", Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("suppliers.supplier.linked", await BodyAsync(response), StringComparison.Ordinal);
        Assert.NotNull((await GetAsync(client, linkedId)).LinkedTenant);
        Assert.Equal((1L, 1L, 0L), await RowsAsync(connectionString, linkedId));
        Assert.Equal(0, await AuditCountAsync(connectionString, "suppliers.supplier.deleted", linkedId));
    }

    [Fact]
    public async Task DeleteIs404ForAnUnknownSupplierAnd403WithoutManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        using var reader = CreateReader(factory);
        var created = await CreateSupplierAsync(client);

        var unknown = await client.DeleteAsync($"{SuppliersUrl()}/{Guid.CreateVersion7()}", Ct);
        var forbidden = await reader.DeleteAsync($"{SuppliersUrl()}/{created.Id}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("suppliers.supplier.not_found", await BodyAsync(unknown), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(created.Id, (await GetAsync(client, created.Id)).Id);
    }

    private static async Task<SupplierResponse> GetAsync(HttpClient client, Guid id)
    {
        var supplier = await client.GetFromJsonAsync<SupplierResponse>($"{SuppliersUrl()}/{id}", Ct);
        Assert.NotNull(supplier);
        return supplier;
    }

    /// <summary>Como el de <c>LinkedSupplierApiTests</c>, con una cuenta bancaria para ver que sigue ahí.</summary>
    private static async Task<Guid> SeedLinkedSupplierAsync(QepApiFactory factory, Guid cityId)
    {
        var wholesaler = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        tenancy.Tenants.Add(Tenant.Create(
            new Modules.Tenancy.Domain.TenantId(wholesaler), $"mayorista-{wholesaler:N}"[..30], "Mayorista Origen", "es-CO",
            "America/Bogota", "yyyy-MM-dd", MembershipId.New(), DateTimeOffset.UtcNow));
        await tenancy.SaveChangesAsync(Ct);

        var suppliers = scope.ServiceProvider.GetRequiredService<SuppliersDbContext>();
        var supplier = Supplier.CreateLinked(
            Guid.Parse(SuppliersApiHarness.TenantId),
            wholesaler,
            new SupplierWriteData(
                "Mayorista Origen", null, "NIT", "900.123.456-7", "CO", cityId, null, null, null, null, 0, null, null,
                [new SupplierBankAccount { BankName = "Bancolombia", AccountNumber = "123-456", Currency = "COP" }], []),
            scope.ServiceProvider.GetRequiredService<ISupplierPhoneNormalizer>(),
            DateTimeOffset.UtcNow);
        suppliers.Suppliers.Add(supplier);
        await suppliers.SaveChangesAsync(Ct);
        return supplier.Id.Value;
    }

    private static async Task<(long Suppliers, long BankAccounts, long Contacts)> RowsAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT (SELECT count(*) FROM suppliers.suppliers WHERE id = @id),
                   (SELECT count(*) FROM suppliers.supplier_bank_accounts WHERE supplier_id = @id),
                   (SELECT count(*) FROM suppliers.supplier_contacts WHERE supplier_id = @id)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    private static async Task<long> AuditCountAsync(string connectionString, string action, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM platform.outbox_messages
            WHERE event_name = 'platform.audit.recorded.v1'
              AND payload->>'action' = @action
              AND payload->>'resourceId' = @id
            """,
            connection);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("id", id.ToString());
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
