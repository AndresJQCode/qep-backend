using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>AddProjectChargeInvoicedResponsible (spec 2026-12-25, tarjeta 817): los cobros ya facturados o pagados toman el responsable que
/// tenga su proyecto al migrar, y lo demás queda igual. Lo guardado es lo que se prueba.</summary>
public sealed class ProjectChargeInvoicedResponsibleMigrationTests
{
    private const string LastMigrationBeforeTheColumn = "20261225141412_AddStoryDependencies";

    private static readonly DateTimeOffset LastChange = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Row(string Status, long Version, DateTimeOffset UpdatedAt, string? InvoiceNumber, decimal Base);

    [Fact]
    public async Task TheMigrationFillsOnlyTheInvoicedAndPaidCharges()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync(LastMigrationBeforeTheColumn, Ct);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        var tenantA = Guid.Parse(TenantId);
        var tenantB = Guid.NewGuid();
        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        var responsibleX = Guid.NewGuid();
        var responsibleY = Guid.NewGuid();
        await InsertProjectAsync(connection, tenantA, projectA, responsibleX);
        await InsertProjectAsync(connection, tenantB, projectB, responsibleY);

        var invoiced = await InsertChargeAsync(connection, tenantA, projectA, 1, "Invoiced", "FV-1");
        var paid = await InsertChargeAsync(connection, tenantA, projectA, 2, "Paid", "FV-2");
        var confirmed = await InsertChargeAsync(connection, tenantA, projectA, 3, "Confirmed", null);
        var voided = await InsertChargeAsync(connection, tenantA, projectA, 4, "Voided", null);
        var draft = await InsertChargeAsync(connection, tenantA, projectA, 5, "Draft", null);
        var ofTenantB = await InsertChargeAsync(connection, tenantB, projectB, 1, "Invoiced", "FV-3");
        Guid[] charges = [invoiced, paid, confirmed, voided, draft, ofTenantB];
        var before = await ReadRowsAsync(connection, charges);

        await migrator.MigrateAsync(null, Ct);

        var frozen = new Dictionary<Guid, Guid?>();
        await using (var select = new NpgsqlCommand(
            "SELECT id, invoiced_responsible_member_id FROM projects.project_charges WHERE id = ANY(@ids)", connection))
        {
            select.Parameters.AddWithValue("ids", charges);
            await using var reader = await select.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                frozen[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);
            }
        }

        Assert.Equal(responsibleX, frozen[invoiced]);
        Assert.Equal(responsibleX, frozen[paid]);
        Assert.Equal(responsibleY, frozen[ofTenantB]);
        Assert.Null(frozen[confirmed]);
        Assert.Null(frozen[voided]);
        Assert.Null(frozen[draft]);
        var after = await ReadRowsAsync(connection, charges);
        Assert.All(charges, charge => Assert.Equal(before[charge], after[charge]));
        Assert.All(after.Values, row => Assert.Equal((7L, LastChange), (row.Version, row.UpdatedAt)));
    }

    private static async Task InsertProjectAsync(NpgsqlConnection connection, Guid tenantId, Guid projectId, Guid responsibleMemberId)
    {
        await using var insert = new NpgsqlCommand(
            "INSERT INTO projects.projects (id, tenant_id, name, status, customer_id, customer_name, responsible_member_id, version, created_at, updated_at) " +
            "VALUES (@id, @tenant, 'Proyecto', 'Active', @customer, 'Verde Esencial S.A.S.', @responsible, 1, now(), now())",
            connection);
        insert.Parameters.AddWithValue("id", projectId);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("customer", Guid.NewGuid());
        insert.Parameters.AddWithValue("responsible", responsibleMemberId);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<Guid> InsertChargeAsync(
        NpgsqlConnection connection, Guid tenantId, Guid projectId, int number, string status, string? invoiceNumber)
    {
        var id = Guid.NewGuid();
        await using var insert = new NpgsqlCommand(
            "INSERT INTO projects.project_charges (id, tenant_id, project_id, number, kind, status, concept, currency, base, taxable_base, " +
            "exempt_base, tax_amount, milestone_id, invoice_number, version, created_at, updated_at) " +
            "VALUES (@id, @tenant, @project, @number, 'Milestone', @status, 'Anticipo', 'USD', 4000000, 3000000, 1000000, 570000, " +
            "gen_random_uuid(), @invoice, 7, @updated, @updated)",
            connection);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("project", projectId);
        insert.Parameters.AddWithValue("number", number);
        insert.Parameters.AddWithValue("status", status);
        insert.Parameters.AddWithValue("invoice", (object?)invoiceNumber ?? DBNull.Value);
        insert.Parameters.AddWithValue("updated", LastChange);
        await insert.ExecuteNonQueryAsync(Ct);
        return id;
    }

    private static async Task<Dictionary<Guid, Row>> ReadRowsAsync(NpgsqlConnection connection, Guid[] charges)
    {
        await using var select = new NpgsqlCommand(
            "SELECT id, status, version, updated_at, invoice_number, base FROM projects.project_charges WHERE id = ANY(@ids)", connection);
        select.Parameters.AddWithValue("ids", charges);
        await using var reader = await select.ExecuteReaderAsync(Ct);
        var rows = new Dictionary<Guid, Row>();
        while (await reader.ReadAsync(Ct))
        {
            rows[reader.GetGuid(0)] = new Row(
                reader.GetString(1),
                reader.GetInt64(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetDecimal(5));
        }

        return rows;
    }
}
