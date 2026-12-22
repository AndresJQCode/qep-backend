using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Invoicing.Infrastructure.Persistence;
using Npgsql;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-2 y CA-4 (spec 2026-12-22 facturas de cobros de proyecto): <c>AddProjectChargeToInvoices</c> sólo agrega, la base exige un solo
/// origen y una sola factura vigente por cobro, y el <c>Down</c> se frena antes de falsear una factura de cobro. Se corre contra la base ya
/// migrada: se baja a <c>MoveCallFailuresFromSiigo</c> y se vuelve a subir. Host propio, fuera del pool: las pruebas hacen DDL.
/// </summary>
public sealed class ProjectChargeSourceMigrationTests
{
    private const string PreviousId = "20261216055002_MoveCallFailuresFromSiigo";

    // Las columnas que ya estaban: la foto de antes y la de después se comparan sobre ellas.
    private const string PreviousColumns =
        "id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay, order_id, kind, status, "
        + "idempotency_key, request_json, provider_invoice_id, number, cufe, provider_total, expected_payments_total, error_code, "
        + "error_detail, attempts, order_version, order_changed, sending_since, unanswered_at, last_unanswered_at, created_by, "
        + "created_at, updated_at";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task MigrateToAsync(string connectionString, string? target)
    {
        await using var context = new InvoicingDbContext(new DbContextOptionsBuilder<InvoicingDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", InvoicingDbContext.Schema))
            .Options);
        await context.GetService<IMigrator>().MigrateAsync(target, Ct);
    }

    // Como la escribe la versión anterior: sin nombrar project_charge_id.
    private static Task InsertOrderInvoiceAsync(string connectionString, Guid tenant, string status, Guid? order = null)
    {
        var id = Guid.CreateVersion7();
        return InvoicingApiHarness.ExecuteAsync(
            connectionString,
            """
            INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
                order_id, kind, status, idempotency_key, request_json, attempts, order_version, order_changed, created_by, created_at,
                updated_at)
            VALUES (@id, @tenant, 'siigo', gen_random_uuid(), interval '24 hours', interval '8 minutes', interval '10 minutes',
                @order, 'Order', @status, @key, '{}', 1, 1, false, gen_random_uuid(), now() - interval '3 hours', now() - interval '2 hours')
            """,
            ("id", id),
            ("tenant", tenant),
            ("order", order ?? Guid.CreateVersion7()),
            ("status", status),
            ("key", $"key-{id:N}"[..26]));
    }

    private static Task InsertAsync(string connectionString, Guid tenant, Guid? order, Guid? charge, string status)
    {
        var id = Guid.CreateVersion7();
        return InvoicingApiHarness.ExecuteAsync(
            connectionString,
            """
            INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
                order_id, project_charge_id, kind, status, idempotency_key, request_json, attempts, order_version, order_changed,
                created_by, created_at, updated_at)
            VALUES (@id, @tenant, 'siigo', gen_random_uuid(), interval '24 hours', interval '8 minutes', interval '10 minutes',
                @order, @charge, @kind, @status, @key, '{}', 1, 1, false, gen_random_uuid(), now(), now())
            """,
            ("id", id),
            ("tenant", tenant),
            ("order", (object?)order ?? DBNull.Value),
            ("charge", (object?)charge ?? DBNull.Value),
            ("kind", charge is null ? "Order" : "ProjectCharge"),
            ("status", status),
            ("key", $"key-{id:N}"[..26]));
    }

    private static async Task<List<string>> SnapshotAsync(string connectionString, string columns)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT row_to_json(t)::text FROM (SELECT {columns} FROM invoicing.invoices) t ORDER BY 1", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static Task<long> CountAsync(string connectionString, string where = "true") =>
        InvoicingApiHarness.ScalarAsync<long>(connectionString, $"SELECT count(*) FROM invoicing.invoices WHERE {where}");

    [Fact]
    public async Task EveryExistingInvoiceStaysTheSame()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, PreviousId);
        var tenant = Guid.CreateVersion7();
        foreach (var status in new[] { "Pending", "Unknown", "Created", "Stamped", "Rejected", "Annulled" })
        {
            await InsertOrderInvoiceAsync(connectionString, tenant, status);
        }

        var before = await SnapshotAsync(connectionString, PreviousColumns);
        Assert.Equal(6, before.Count);

        await MigrateToAsync(connectionString, null);

        Assert.Equal(before, await SnapshotAsync(connectionString, PreviousColumns));
        Assert.Equal(6L, await CountAsync(connectionString, "project_charge_id IS NULL"));
        Assert.Equal(6L, await CountAsync(connectionString));
    }

    [Fact]
    public async Task AnInvoiceWrittenByThePreviousVersionStillFits()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();

        await InsertOrderInvoiceAsync(connectionString, Guid.CreateVersion7(), "Pending");

        Assert.Equal(1L, await CountAsync(connectionString, "project_charge_id IS NULL"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInvoiceWithoutASourceOrWithBothIsRefused(bool both)
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(
            connectionString, Guid.CreateVersion7(), both ? Guid.CreateVersion7() : null, both ? Guid.CreateVersion7() : null, "Pending"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        Assert.Equal("CK_invoices_source", refused.ConstraintName);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Unknown")]
    [InlineData("Created")]
    [InlineData("Stamped")]
    [InlineData("StampRejected")]
    public async Task ASecondLiveInvoiceOfTheSameProjectChargeIsRefused(string first)
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var tenant = Guid.CreateVersion7();
        var charge = Guid.CreateVersion7();
        await InsertAsync(connectionString, tenant, null, charge, first);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(connectionString, tenant, null, charge, "Pending"));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Equal("IX_invoices_tenant_project_charge", refused.ConstraintName);
    }

    [Theory]
    [InlineData("Rejected")]
    [InlineData("Failed")]
    [InlineData("Annulled")]
    public async Task AProjectChargeCanBeInvoicedAgainAfterItsInvoiceIsReleased(string released)
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var tenant = Guid.CreateVersion7();
        var charge = Guid.CreateVersion7();
        await InsertAsync(connectionString, tenant, null, charge, released);

        await InsertAsync(connectionString, tenant, null, charge, "Pending");

        Assert.Equal(2L, await CountAsync(connectionString));
    }

    [Fact]
    public async Task TwoProjectChargesAndTheSameIdInAnotherTenantDoNotCollide()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var tenant = Guid.CreateVersion7();
        var charge = Guid.CreateVersion7();

        await InsertAsync(connectionString, tenant, null, charge, "Pending");
        await InsertAsync(connectionString, tenant, null, Guid.CreateVersion7(), "Pending");
        await InsertAsync(connectionString, Guid.CreateVersion7(), null, charge, "Pending");

        Assert.Equal(3L, await CountAsync(connectionString));
    }

    [Fact]
    public async Task RevertingStopsWhenAProjectChargeHasAnInvoice()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var tenant = Guid.CreateVersion7();
        await InsertOrderInvoiceAsync(connectionString, tenant, "Stamped");
        await InsertAsync(connectionString, tenant, null, Guid.CreateVersion7(), "Created");
        var before = await SnapshotAsync(connectionString, "*");

        var error = await Record.ExceptionAsync(() => MigrateToAsync(connectionString, PreviousId));

        var refused = Assert.IsType<PostgresException>(error);
        Assert.Equal("P0001", refused.SqlState);
        Assert.Contains(" 1 ", refused.MessageText, StringComparison.Ordinal);
        Assert.Equal(before, await SnapshotAsync(connectionString, "*"));

        // Sólo con facturas de pedido baja, y las conserva.
        await InvoicingApiHarness.ExecuteAsync(connectionString, "DELETE FROM invoicing.invoices WHERE project_charge_id IS NOT NULL");
        var orders = await SnapshotAsync(connectionString, PreviousColumns);

        await MigrateToAsync(connectionString, PreviousId);

        Assert.Equal(orders, await SnapshotAsync(connectionString, PreviousColumns));
        Assert.Single(orders);
    }
}
