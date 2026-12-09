using System.Net;
using BuildingBlocks.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Store.Application;
using Modules.Store.Domain;
using Npgsql;
using static Modules.Store.IntegrationTests.StoreApiHarness;

namespace Modules.Store.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3: el purgador de Store deja sin filas la tienda de la empresa que se elimina (dominio, moneda y los
/// consentimientos de sus pedidos) y no toca la de la otra. Se siembra por la API de ajustes de la tienda y el servicio de
/// consentimientos, y se mira la base.
/// </summary>
public sealed class StoreTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoStoreRowOfTheTenant()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body());
        var witness = await OpenAnotherStoreAsync(fixture);
        await AddConsentAsync(fixture, StoreSettingsFixture.Tenant);
        await AddConsentAsync(fixture, witness);
        var connectionString = fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        using var scope = fixture.Factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "store");
        var witnessBefore = await RowsAsync(connectionString, purger, witness);
        var before = await RowsAsync(connectionString, purger, StoreSettingsFixture.Tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(purger.Tables, table => Assert.True(before[table.Table] > 0, $"{table.Table} was not seeded"));

        var purged = await purger.PurgeAsync(StoreSettingsFixture.Tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(connectionString, purger, StoreSettingsFixture.Tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(connectionString, purger, witness));
        Assert.Equal(0, await purger.PurgeAsync(StoreSettingsFixture.Tenant, Ct));
    }

    /// <summary>La tienda de otra empresa, guardada por la misma API de ajustes. Devuelve su id.</summary>
    private static async Task<Guid> OpenAnotherStoreAsync(StoreSettingsFixture fixture)
    {
        await SeedTenantAsync(fixture.Factory, OtherTenantId);
        var other = fixture.ClientFor(OtherTenantId, "store.settings.manage", "companies.company.manage", "catalog.product.manage");
        var otherCompany = await CreateCompanyAsync(other, Guid.Parse(OtherTenantId), "Otra SAS", ("Bancolombia", "Z-COP-9", "COP"));
        await CreateProductAsync(
            other, Guid.Parse(OtherTenantId), "OTRA-1", "Otra", new Dictionary<string, decimal> { ["COP"] = 1000m });
        var body = fixture.Body(values =>
        {
            values["slug"] = "otra-tienda";
            values["currencies"] = new[] { fixture.CurrencyEntry("COP", "Bancolombia", "Z-COP-9", companyId: otherCompany.Id) };
        });
        var saved = await fixture.PutAsync(body, ifMatch: "0", client: other, tenantId: OtherTenantId);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return Guid.Parse(OtherTenantId);
    }

    /// <summary>El consentimiento del invitado de un pedido de la tienda.</summary>
    private static async Task AddConsentAsync(StoreSettingsFixture fixture, Guid tenantId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var now = DateTimeOffset.UtcNow;
        scope.ServiceProvider.GetRequiredService<IStoreOrderConsents>().Add(
            StoreOrderConsent.Create(
                Guid.CreateVersion7(), tenantId, new StoreConsent(now, "203.0.113.5", "https://demo.test/politica", now)));
        await scope.ServiceProvider.GetRequiredService<IStoreUnitOfWork>().SaveChangesAsync(Ct);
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
