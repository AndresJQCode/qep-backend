using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Invoicing.Infrastructure.Persistence;
using Modules.Invoicing.Infrastructure.Persistence.Migrations;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-1 (spec 2026-12-15, «Datos y migraciones»): <c>InitialInvoicing</c> rellena <c>invoicing.company_providers</c> desde
/// <c>siigo.settings</c> con la empresa de cada conexión viva, y sólo agrega: nunca borra ni pisa una fila. Se corre contra la base ya
/// migrada (Siigo e Integrations incluidos): la migración de Invoicing se baja a <c>0</c> (su <c>Down</c> sólo quita la tabla), se
/// siembra el estado de antes y se vuelve a subir con <see cref="IMigrator"/>.
/// </summary>
public sealed class InvoicingMigrationTests
{
    private const string InitialInvoicingId = "20261215182831_InitialInvoicing";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InvoicingDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<InvoicingDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", InvoicingDbContext.Schema))
            .Options);

    private static async Task InsertSettingsAsync(string connectionString, Guid tenantId, Guid connectionId, Guid? companyId) =>
        await InvoicingApiHarness.ExecuteAsync(
            connectionString,
            """
            INSERT INTO siigo.settings (connection_id, tenant_id, company_id, send_to_dian, send_mail, freight_separate_invoice, price_mode, version)
            VALUES (@connection, @tenant, @company, false, false, false, 'BaseWithDiscount', 0)
            """,
            ("connection", connectionId),
            ("tenant", tenantId),
            ("company", (object?)companyId ?? DBNull.Value));

    // El estado de antes de Facturación: dos conexiones de Siigo con empresa, una sin empresa y una cuya conexión ya no existe.
    private sealed record BeforeInvoicing(Guid CafeCompany, Guid NorthCompany, Guid VanishedCompany, Guid Main, Guid North, Guid Free, Guid Vanished);

    private static async Task<BeforeInvoicing> SeedBeforeAsync(InvoicingWorld world)
    {
        var free = await InvoicingApiHarness.LinkSiigoConnectionAsync(world.Factory, world.TenantId, "Siigo libre");
        using var seed = InvoicingApiHarness.CreateClient(
            world.Factory, world.OwnerUserId, world.TenantId, InvoicingApiHarness.SeedPermissions);
        var vanishedCompany = await InvoicingApiHarness.CreateCompanyAsync(seed, world.TenantId, "Panadería del Valle SAS", "902333444");
        var vanished = Guid.CreateVersion7();
        await using (var context = NewContext(world.ConnectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync("0", Ct);
        }

        await InsertSettingsAsync(world.ConnectionString, world.TenantId, world.MainConnection, world.CafeCompany);
        await InsertSettingsAsync(world.ConnectionString, world.TenantId, world.NorthConnection, world.NorthCompany);
        await InsertSettingsAsync(world.ConnectionString, world.TenantId, free, null);
        await InsertSettingsAsync(world.ConnectionString, world.TenantId, vanished, vanishedCompany);
        return new BeforeInvoicing(world.CafeCompany, world.NorthCompany, vanishedCompany, world.MainConnection, world.NorthConnection, free, vanished);
    }

    private static async Task MigrateUpAsync(string connectionString)
    {
        await using var context = NewContext(connectionString);
        await context.GetService<IMigrator>().MigrateAsync(InitialInvoicingId, Ct);
    }

    [Fact]
    public async Task EachSiigoCompanyIsAssignedToItsConnection()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        var before = await SeedBeforeAsync(world);

        await MigrateUpAsync(world.ConnectionString);

        var rows = await RowsAsync(world);
        Assert.Equal(
            [
                (before.CafeCompany, "siigo", (Guid?)before.Main, 1L),
                (before.NorthCompany, "siigo", before.North, 1L),
            ],
            rows.OrderBy(row => row.Company == before.CafeCompany ? 0 : 1));
        Assert.DoesNotContain(rows, row => row.Company == before.VanishedCompany);

        // Correrlo otra vez no duplica ni pisa: el relleno es un INSERT ... ON CONFLICT DO NOTHING.
        await InvoicingApiHarness.ExecuteAsync(world.ConnectionString, "UPDATE invoicing.company_providers SET version = 7");
        await InvoicingApiHarness.ExecuteAsync(world.ConnectionString, InitialInvoicing.BackfillSql);
        Assert.Equal(2, (await RowsAsync(world)).Count);
        Assert.All(await RowsAsync(world), row => Assert.Equal(7L, row.Version));
    }

    [Fact]
    public async Task TheBackfilledRowsAppearInTheList()
    {
        await using var world = await InvoicingWorld.CreateAsync();
        await SeedBeforeAsync(world);
        await MigrateUpAsync(world.ConnectionString);

        using var request = new HttpRequestMessage(HttpMethod.Get, world.CompaniesRoute);
        using var response = await world.Client.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync("invoicing_companies_after_migration.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var companies = (await InvoicingWorld.ReadAsync(response)).GetProperty("companies").EnumerateArray()
            .ToDictionary(company => company.GetProperty("name").GetString()!);
        Assert.Equal("Siigo principal", companies["Café La Montaña SAS"].GetProperty("connection").GetProperty("name").GetString());
        Assert.Equal("Siigo norte", companies["Distribuidora Norte SAS"].GetProperty("connection").GetProperty("name").GetString());
        Assert.Equal("siigo", companies["Café La Montaña SAS"].GetProperty("provider").GetProperty("key").GetString());
        Assert.Equal(
            System.Text.Json.JsonValueKind.Null,
            companies["Panadería del Valle SAS"].GetProperty("provider").ValueKind);
    }

    private static async Task<List<(Guid Company, string? Provider, Guid? Connection, long Version)>> RowsAsync(InvoicingWorld world)
    {
        await using var connection = new Npgsql.NpgsqlConnection(world.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT company_id, provider_key, connection_id, version FROM invoicing.company_providers WHERE tenant_id = @tenant", connection);
        command.Parameters.AddWithValue("tenant", world.TenantId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(Guid, string?, Guid?, long)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.GetInt64(3)));
        }

        return rows;
    }
}
