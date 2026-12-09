using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Npgsql;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Customers deja sin filas toda tabla suya de la empresa que se elimina y no toca las de la
/// otra. Se siembra por la API del módulo y por el servicio de consentimientos del bot, y se mira la base.
/// </summary>
public sealed class CustomersTenantDataPurgerTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Witness = Guid.Parse(OtherTenantId);

    private static readonly string[] Permissions =
    [
        CustomersPermissions.CustomerRead, CustomersPermissions.CustomerManage, CustomersPermissions.ClassificationRead,
        CustomersPermissions.ClassificationManage, CustomersPermissions.TagManage,
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoCustomerRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var lease = await RentAsync();
        await SeedAsync(lease.Factory, Tenant, TenantId);
        await SeedAsync(lease.Factory, Witness, OtherTenantId);
        using var scope = lease.Factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var connectionString = lease.Database.GetConnectionString();
        var witnessBefore = await RowsAsync(connectionString, purger, Witness);
        var before = await RowsAsync(connectionString, purger, Tenant);
        // Lo que el sembrado deja: sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        foreach (var seeded in new[]
                 {
                     "client_classifications", "customer_notes", "customer_tags", "customers", "data_consents", "tags",
                 })
        {
            Assert.True(before[seeded] > 0, $"{seeded} was not seeded");
        }

        var purged = await purger.PurgeAsync(Tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(connectionString, purger, Tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(connectionString, purger, Witness));
        Assert.Equal(0, await purger.PurgeAsync(Tenant, Ct));
    }

    [Fact]
    public async Task TheCountIsTheTenantCustomers()
    {
        await using var lease = await RentAsync();
        await SeedAsync(lease.Factory, Tenant, TenantId);
        await SeedAsync(lease.Factory, Witness, OtherTenantId);
        using var client = ClientOf(lease.Factory, TenantId);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client, "Grande", "GRA");
        await CreateCustomerAsync(client, city.CityId, classification.Id, "Tercero S.A.S.", "900.333.333-3");
        using var scope = lease.Factory.Services.CreateScope();

        var counts = await PurgerOf(scope).CountAsync(Tenant, Ct);

        // El sembrado de la empresa deja uno y el de arriba otro.
        Assert.Equal(TenantDataCounts.Zero with { Customers = 2 }, counts);
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "customers");

    private static HttpClient ClientOf(CustomersApiHarness.QepApiFactory factory, string tenantId) =>
        CreateClient(factory, SubjectId, tenantId, Permissions);

    /// <summary>Un cliente con dirección, nota, etiqueta, clasificación y consentimiento del bot.</summary>
    private static async Task SeedAsync(CustomersApiHarness.QepApiFactory factory, Guid tenant, string tenantId)
    {
        using var client = ClientOf(factory, tenantId);
        var city = await EnsureCityAsync(client);
        var classification = await CreateClassificationAsync(client, tenantId: tenantId);
        var customer = await CreateCustomerAsync(
            client, city.CityId, classification.Id, "Verde Esencial S.A.S.", "900.123.456-1", tenantId);
        await AddAddressAsync(client, customer.Id, city.CityId, tenantId: tenantId);

        var url = $"{CustomersUrl(tenantId)}/{customer.Id}";
        (await client.PostAsJsonAsync($"{url}/notes", new { body = "Prefiere factura electrónica." }, Ct)).EnsureSuccessStatusCode();
        var tag = await client.PostAsJsonAsync($"{CustomersUrl(tenantId)}/tags", new { name = "VIP", color = "blue" }, Ct);
        tag.EnsureSuccessStatusCode();
        var tagId = (await tag.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        (await client.PutAsJsonAsync($"{url}/tags", new { tagIds = new[] { tagId } }, Ct)).EnsureSuccessStatusCode();

        await using var scope = factory.Services.CreateAsyncScope();
        var consents = scope.ServiceProvider.GetRequiredService<ICustomerDataConsents>();
        var outcome = await consents.RecordFromChatbotAsync(
            new ChatbotDataConsentRecord(
                tenant,
                customer.Id,
                DataConsentEvent.Accepted,
                DateTimeOffset.UtcNow.AddMinutes(-30),
                new DataConsentIdentity(Guid.CreateVersion7(), DataConsentChannel.WhatsApp, "CO.123456789", "573001234567"),
                new ChatbotConsentEvidence(
                    "¿Aceptas nuestra política de datos?", Guid.CreateVersion7(), Guid.CreateVersion7(), "wamid.HBgM",
                    Guid.CreateVersion7(), "Bienvenida", Guid.CreateVersion7(), 3, "n4")),
            Ct);
        Assert.Equal(DataConsentRecordOutcome.Recorded, outcome);
    }

    private static async Task<Dictionary<string, long>> RowsAsync(string connectionString, ITenantDataPurger purger, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var rows = new Dictionary<string, long>();
        foreach (var table in purger.Tables)
        {
            // El nombre sale de la lista del propio purgador, nunca de una entrada.
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {table.Schema}.{table.Table} WHERE {table.Column} = @tenant", connection);
            command.Parameters.AddWithValue("tenant", tenantId);
            rows[table.Table] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return rows;
    }
}
