using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Companies.Infrastructure.Persistence;
using Npgsql;
using static Modules.Companies.IntegrationTests.CompaniesApiHarness;

namespace Modules.Companies.IntegrationTests;

/// <summary>AddCompanyBankCodeAndAccountType (spec 2026-12-13): enlaza sólo las cuentas cuyo nombre coincide exacto (sin
/// distinguir mayúsculas ni espacios de borde) con el catálogo, y no toca ningún valor ya guardado.</summary>
public sealed class CompanyBankCodeMigrationTests
{
    private const string LastMigrationBeforeBankCode = "20261128120258_AddCostaRicaCompanyDocumentTypes";

    [Fact]
    public async Task TheMigrationLinksTheAccountsWhoseNameMatchesTheCatalog()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CompaniesDbContext>();
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync(LastMigrationBeforeBankCode, TestContext.Current.CancellationToken);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        Guid cityId;
        await using (var city = new NpgsqlCommand("SELECT id FROM geography.cities LIMIT 1", connection))
        {
            cityId = (Guid)(await city.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        }

        var companyId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO companies.companies (id, tenant_id, name, tax_id, country, document_type, city_id, is_active, version, created_at, updated_at) " +
            "VALUES (@id, @tenant, 'Andes Logistica S.A.S.', '900123456', 'CO', 'NIT', @city, true, 1, now(), now()); " +
            "INSERT INTO companies.company_bank_accounts (company_id, bank_name, account_number, currency) VALUES " +
            "(@id, 'bancolombia', 'CTA-1', 'COP'), (@id, '  BANCO DE BOGOTÁ  ', 'CTA-2', 'COP'), " +
            "(@id, '(banco sin especificar)', 'CTA-3', 'COP')",
            connection))
        {
            insert.Parameters.AddWithValue("id", companyId);
            insert.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            insert.Parameters.AddWithValue("city", cityId);
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        var rows = new List<(string BankName, string? BankCode, string? AccountType)>();
        await using (var select = new NpgsqlCommand(
            "SELECT bank_name, bank_code, account_type FROM companies.company_bank_accounts " +
            "WHERE company_id = @id ORDER BY account_number",
            connection))
        {
            select.Parameters.AddWithValue("id", companyId);
            await using var reader = await select.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                rows.Add((
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        Assert.Equal(
            [
                ("bancolombia", "1007", null),
                ("  BANCO DE BOGOTÁ  ", "1001", null),
                ("(banco sin especificar)", null, null),
            ],
            rows);
    }
}
