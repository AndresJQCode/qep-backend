using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Infrastructure.Persistence;
using Npgsql;
using static Modules.Hr.IntegrationTests.HrApiHarness;

namespace Modules.Hr.IntegrationTests;

/// <summary>AddEmployeeBankCode (spec 2026-12-13): enlaza sólo los empleados cuyo banco coincide exacto (sin distinguir
/// mayúsculas ni espacios de borde) con el catálogo, y no toca ningún valor ya guardado. Los datos son inventados.</summary>
public sealed class EmployeeBankCodeMigrationTests
{
    private const string LastMigrationBeforeBankCode = "20261203152625_AddGeneralIllnessRates";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheMigrationLinksTheEmployeesWhoseBankNameMatchesTheCatalog()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<HrDbContext>();
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync(LastMigrationBeforeBankCode, Ct);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO hr.employees (id, tenant_id, first_name, last_name, document_type, document_number, country, " +
            "contributor_subtype, foreign_pension_exempt, rest_days, payment_method, bank_name, bank_account_type, " +
            "bank_account_number, status, version, created_at, updated_at) " +
            "SELECT gen_random_uuid(), @tenant, 'Ana', 'Pérez', 'CC', row.document, 'CO', 'Standard', false, 'Sunday', " +
            "row.method, row.bank, row.account_type, row.account, 'Active', 1, now(), now() " +
            "FROM (VALUES " +
            "('1', 'BankTransfer', 'bancolombia', 'Savings', '111'), " +
            "('2', 'BankTransfer', '  BANCO DE BOGOTÁ  ', 'Checking', '222'), " +
            "('3', 'BankTransfer', 'Banco de mi pueblo', 'Savings', '333'), " +
            "('4', 'Other', NULL, NULL, NULL)) AS row(document, method, bank, account_type, account)",
            connection))
        {
            insert.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await migrator.MigrateAsync(null, Ct);

        var rows = new List<(string? BankCode, string? BankName, string? AccountType, string? AccountNumber)>();
        await using (var select = new NpgsqlCommand(
            "SELECT bank_code, bank_name, bank_account_type, bank_account_number FROM hr.employees " +
            "WHERE tenant_id = @tenant ORDER BY document_number",
            connection))
        {
            select.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            await using var reader = await select.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                rows.Add((Text(reader, 0), Text(reader, 1), Text(reader, 2), Text(reader, 3)));
            }
        }

        Assert.Equal(
            [
                ("1007", "bancolombia", "Savings", "111"),
                ("1001", "  BANCO DE BOGOTÁ  ", "Checking", "222"),
                (null, "Banco de mi pueblo", "Savings", "333"),
                (null, null, null, null),
            ],
            rows);
    }

    private static string? Text(NpgsqlDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetString(column);
}
