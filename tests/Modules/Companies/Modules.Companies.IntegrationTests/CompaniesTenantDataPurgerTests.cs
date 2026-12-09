using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Companies.IntegrationTests.CompaniesApiHarness;

namespace Modules.Companies.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.4: el purgador de Companies deja sin filas las empresas del tenant que se elimina (con sus tasas de
/// retención y cuentas bancarias) y no toca las de la otra; corre en la etapa posterior porque Pos la referencia por FK.
/// </summary>
public sealed class CompaniesTenantDataPurgerTests
{
    private static readonly string[] Permissions =
    [
        CompaniesPermissions.CompanyRead, CompaniesPermissions.CompanyManage, CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage,
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoCompanyRowOfTheTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedAsync(factory, TenantId);
        await SeedAsync(factory, OtherTenantId);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var tenant = Guid.Parse(TenantId);
        var witness = Guid.Parse(OtherTenantId);
        var witnessBefore = await RowsAsync(database, purger, witness);
        var before = await RowsAsync(database, purger, tenant);
        Assert.All(purger.Tables, table => Assert.True(before[table.Table] > 0, $"{table.Table} was not seeded"));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await RowsAsync(database, purger, tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await RowsAsync(database, purger, witness));
        Assert.Equal(0, await purger.PurgeAsync(tenant, Ct));
    }

    // La FK de pos.cash_sessions.company_id es RESTRICT: Companies corre después de los purgadores que la referencian, y la prueba
    // con una caja de verdad vive en PosTenantDataPurgerTests (el proyecto de Pos sabe abrirla).
    [Fact]
    public async Task TheCompaniesPurgerRunsAfterThePosOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var scope = factory.Services.CreateScope();

        var purgers = scope.ServiceProvider.GetServices<ITenantDataPurger>().ToList();

        Assert.Equal(TenantDataPurgeStage.AfterReferrers, PurgerOf(scope).Stage);
        Assert.Equal(
            TenantDataPurgeStage.Default, purgers.Single(purger => purger.Source == "pos").Stage);
        Assert.All(
            purgers.Where(purger => purger.Source != "companies"),
            purger => Assert.True(purger.Stage < TenantDataPurgeStage.AfterReferrers, purger.Source));
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "companies");

    /// <summary>Una empresa con cuenta bancaria y una tasa de retención municipal.</summary>
    private static async Task SeedAsync(QepApiFactory factory, string tenantId)
    {
        using var client = CreateClient(factory, SubjectId, tenantId, Permissions);
        var cityId = await EnsureCityIdAsync(client);
        var company = await CreateCompanyAsync(client, "Andes", "CTA-1", tenantId: tenantId, cityId: cityId);
        var rate = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates",
            new { name = "ReteICA", percentage = 0.966m, type = "ReteICA", country = "CO", cityId, appliesTo = "All" },
            Ct);
        Assert.Equal(HttpStatusCode.Created, rate.StatusCode);
        var rateId = (await rate.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        var updated = await client.PutAsJsonAsync(
            $"{CompaniesUrl(tenantId)}/{company.Id}",
            new
            {
                name = "Andes",
                bankAccounts = new[] { BankAccount("CTA-1") },
                taxId = "900.111.222-3",
                country = "CO",
                documentType = "NIT",
                cityId,
                withholdingTaxRateIds = new[] { rateId },
            },
            Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
    }

    private static async Task<Dictionary<string, long>> RowsAsync(PostgreSqlContainer database, ITenantDataPurger purger, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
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
