using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Invoicing.Infrastructure.Persistence;
using Modules.Invoicing.Infrastructure.Persistence.Migrations;
using Modules.Siigo.Infrastructure.Persistence.Migrations;
using Npgsql;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-3 (spec 2026-12-15 facturas y tandas, §2 «Esquema y migración de datos»): <c>MoveInvoicesFromSiigo</c> mueve las tres tablas de
/// <c>siigo</c> a <c>invoicing</c> en el mismo lugar (<c>SET SCHEMA</c>): no copia ni borra una fila, y conserva ids, estados y claves de
/// idempotencia. Las guardas abortan sin cambiar nada. Se corre contra la base ya migrada: la migración de Invoicing se baja a
/// <c>InitialInvoicing</c> (el <c>Down</c> devuelve las tablas a <c>siigo</c>), se siembra el estado de antes por SQL y se vuelve a subir.
/// Host propio, fuera del pool: las pruebas hacen DDL.
/// </summary>
public sealed class InvoiceMoveMigrationTests
{
    private const string InitialInvoicingId = "20261215182831_InitialInvoicing";
    private static readonly string MoveId = typeof(MoveInvoicesFromSiigo).GetCustomAttribute<MigrationAttribute>()!.Id;

    // El relleno de AddSiigoBackgroundInvoicing que la ventana corre antes de mover las facturas. Es internal de Siigo: se lee por reflexión.
    private static readonly string SiigoBackfillSql = (string)typeof(AddSiigoBackgroundInvoicing)
        .GetField("BackfillSql", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InvoicingDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<InvoicingDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", InvoicingDbContext.Schema))
            .Options);

    private static async Task MigrateToAsync(string connectionString, string target)
    {
        await using var context = NewContext(connectionString);
        await context.GetService<IMigrator>().MigrateAsync(target, Ct);
    }

    private static Task ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters) =>
        InvoicingApiHarness.ExecuteAsync(connectionString, sql, parameters);

    /// <summary>Lo que se siembra: seis facturas (una por estado y por tipo) y dos tandas con cuatro ítems cerrados.</summary>
    private sealed record Seeded(Guid Tenant, Guid Connection, List<Guid> Invoices, List<Guid> Batches, List<Guid> Items);

    private static async Task<Seeded> SeedAsync(string connectionString)
    {
        var tenant = Guid.CreateVersion7();
        var connection = Guid.CreateVersion7();
        List<(string Status, string Kind, string? SiigoId, string? Number, string? Cufe, decimal? Total, string? Code, string? Detail, bool Sent)> rows =
        [
            ("Pending", "Order", null, null, null, null, "siigo.invoice.interrupted", null, true),
            ("Unknown", "Order", null, null, null, null, null, null, true),
            ("Created", "Freight", null, "FV-1-77", null, 119000m, null, null, false),
            ("Stamped", "Order", "sid-stamped", "FV-1-78", "cufe-78", 238000m, null, null, false),
            ("Rejected", "Order", null, null, null, null, "siigo.invoice.rejected", "invalid_total_payments: 238000", false),
            ("Annulled", "Order", "sid-annulled", "FV-1-79", "cufe-79", 100m, "siigo.invoice.annulled_in_siigo", null, false),
        ];
        var invoices = new List<Guid>();
        foreach (var row in rows)
        {
            var id = Guid.CreateVersion7();
            invoices.Add(id);
            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO siigo.invoices (id, tenant_id, connection_id, order_id, kind, status, idempotency_key, request_json,
                    siigo_invoice_id, number, cufe, siigo_total, expected_payments_total, error_code, error_detail, attempts,
                    order_version, order_changed, sending_since, unanswered_at, last_unanswered_at, created_by, created_at, updated_at)
                VALUES (@id, @tenant, @connection, gen_random_uuid(), @kind, @status, @key, @request,
                    @siigoId, @number, @cufe, @total, NULL, @code, @detail, 2,
                    5, false, NULL, CASE WHEN @sent THEN now() - interval '1 hour' END, NULL, gen_random_uuid(),
                    now() - interval '3 hours', now() - interval '2 hours')
                """,
                ("id", id),
                ("tenant", tenant),
                ("connection", connection),
                ("kind", row.Kind),
                ("status", row.Status),
                ("key", $"key-{id:N}"[..26]),
                ("request", $"{{\"customer\":\"{id:N}\"}}"),
                ("siigoId", (object?)row.SiigoId ?? DBNull.Value),
                ("number", (object?)row.Number ?? DBNull.Value),
                ("cufe", (object?)row.Cufe ?? DBNull.Value),
                ("total", (object?)row.Total ?? DBNull.Value),
                ("code", (object?)row.Code ?? DBNull.Value),
                ("detail", (object?)row.Detail ?? DBNull.Value),
                ("sent", row.Sent));
        }

        var batches = new List<Guid>();
        var items = new List<Guid>();
        string[] itemStates = ["Invoiced", "Skipped", "Failed", "ToConfirm"];
        for (var batchIndex = 0; batchIndex < 2; batchIndex++)
        {
            var batchId = Guid.CreateVersion7();
            batches.Add(batchId);
            await ExecuteAsync(
                connectionString,
                "INSERT INTO siigo.invoice_batches (id, tenant_id, requested_by, created_at, finished_at) VALUES (@id, @tenant, gen_random_uuid(), now(), now())",
                ("id", batchId),
                ("tenant", tenant));
            for (var position = 0; position < 2; position++)
            {
                var itemId = Guid.CreateVersion7();
                items.Add(itemId);
                var index = batchIndex * 2 + position;
                await ExecuteAsync(
                    connectionString,
                    """
                    INSERT INTO siigo.invoice_batch_items (id, batch_id, tenant_id, order_id, position, status, error_code, missing_codes,
                        invoice_number, invoice_id, payments_json, order_mark_failed, attempts, available_at, updated_at)
                    VALUES (@id, @batch, @tenant, gen_random_uuid(), @position, @status, @code, '', @number, @invoice, NULL, false, 1, now(), now())
                    """,
                    ("id", itemId),
                    ("batch", batchId),
                    ("tenant", tenant),
                    ("position", position),
                    ("status", itemStates[index]),
                    ("code", index == 2 ? "siigo.invoice.freight_pending" : (object)DBNull.Value),
                    ("number", index == 0 ? "FV-1-78" : (object)DBNull.Value),
                    ("invoice", index == 0 ? invoices[3] : (object)DBNull.Value));
            }
        }

        return new Seeded(tenant, connection, invoices, batches, items);
    }

    // Las dos columnas que cambiaron de nombre salen con el nombre nuevo, para que las filas de antes y de después se comparen igual.
    private static string InvoiceColumns(string idColumn, string totalColumn) =>
        $"id, tenant_id, connection_id, order_id, kind, status, idempotency_key, request_json, {idColumn} AS provider_invoice_id, number, cufe, "
        + $"{totalColumn} AS provider_total, expected_payments_total, "
        + "error_code, error_detail, attempts, order_version, order_changed, sending_since, unanswered_at, last_unanswered_at, created_by, "
        + "created_at, updated_at";

    private static async Task<List<string>> SnapshotAsync(string connectionString, string table, string orderBy, string columns)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT row_to_json(t)::text FROM (SELECT {columns} FROM {table}) t ORDER BY 1", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static Task<List<string>> InvoicesAsync(string connectionString, string table, string idColumn, string totalColumn) =>
        SnapshotAsync(connectionString, table, "id", InvoiceColumns(idColumn, totalColumn));

    private const string ItemColumns =
        "id, batch_id, tenant_id, order_id, position, status, error_code, missing_codes, invoice_number, invoice_id, payments_json, "
        + "order_mark_failed, attempts, available_at, lease_until, updated_at";

    private static async Task<List<(string Status, string Kind, long Count)>> CountsAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT status, kind, count(*) FROM {table} GROUP BY 1, 2 ORDER BY 1, 2", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(string, string, long)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
        }

        return rows;
    }

    private static async Task<bool> ExistsAsync(string connectionString, string table) =>
        await InvoicingApiHarness.ScalarAsync<bool>(connectionString, "SELECT to_regclass(@table) IS NOT NULL", ("table", table));

    private static PostgresException? PostgresOf(Exception? exception)
    {
        while (exception is not null)
        {
            if (exception is PostgresException postgres)
            {
                return postgres;
            }

            exception = exception.InnerException;
        }

        return null;
    }

    [Fact]
    public async Task EveryInvoiceBatchAndItemKeepsItsIdStatusAndKey()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, InitialInvoicingId);
        var seeded = await SeedAsync(connectionString);
        var invoicesBefore = await InvoicesAsync(connectionString, "siigo.invoices", "siigo_invoice_id", "siigo_total");
        var countsBefore = await CountsAsync(connectionString, "siigo.invoices");
        var itemsBefore = await SnapshotAsync(connectionString, "siigo.invoice_batch_items", "id", ItemColumns);
        var batchesBefore = await SnapshotAsync(connectionString, "siigo.invoice_batches", "id", "id, tenant_id, requested_by, created_at, finished_at");
        Assert.Equal(6, invoicesBefore.Count);

        await MigrateToAsync(connectionString, MoveId);

        // Mismos conteos por estado y tipo, y cada fila igual (el siigo_invoice_id y el siigo_total sólo cambiaron de nombre).
        Assert.Equal(countsBefore, await CountsAsync(connectionString, "invoicing.invoices"));
        Assert.Equal(invoicesBefore, await InvoicesAsync(connectionString, "invoicing.invoices", "provider_invoice_id", "provider_total"));
        Assert.Equal(itemsBefore, await SnapshotAsync(connectionString, "invoicing.invoice_batch_items", "id", ItemColumns));
        Assert.Equal(
            batchesBefore,
            await SnapshotAsync(connectionString, "invoicing.invoice_batches", "id", "id, tenant_id, requested_by, created_at, finished_at"));
        Assert.Equal(
            seeded.Invoices.Count,
            await InvoicingApiHarness.ScalarAsync<long>(connectionString, "SELECT count(*) FROM invoicing.invoices WHERE provider_key = 'siigo'"));
        Assert.Equal(
            seeded.Invoices.Count,
            await InvoicingApiHarness.ScalarAsync<long>(
                connectionString,
                "SELECT count(*) FROM invoicing.invoices WHERE stale_after = interval '24 hours' AND send_lease = interval '8 minutes' "
                + "AND missing_resolution_delay = interval '10 minutes'"));
        // Los ítems siguen colgando de su tanda y de su factura, por los mismos ids.
        Assert.Equal(
            seeded.Items.Count,
            await InvoicingApiHarness.ScalarAsync<long>(
                connectionString,
                "SELECT count(*) FROM invoicing.invoice_batch_items i JOIN invoicing.invoice_batches b ON b.id = i.batch_id"));
        Assert.Equal(
            seeded.Invoices[3],
            await InvoicingApiHarness.ScalarAsync<Guid>(
                connectionString,
                "SELECT i.invoice_id FROM invoicing.invoice_batch_items i JOIN invoicing.invoices v ON v.id = i.invoice_id WHERE v.status = 'Stamped'"));
        Assert.False(await ExistsAsync(connectionString, "siigo.invoices"));
        Assert.False(await ExistsAsync(connectionString, "siigo.invoice_batches"));
        Assert.False(await ExistsAsync(connectionString, "siigo.invoice_batch_items"));
        // Los valores guardados de un documento legal no se reescriben: siguen diciendo «siigo».
        Assert.Equal(
            1L,
            await InvoicingApiHarness.ScalarAsync<long>(
                connectionString, "SELECT count(*) FROM invoicing.invoices WHERE error_code = 'siigo.invoice.annulled_in_siigo'"));
    }

    [Fact]
    public async Task TheCurrentInvoiceIndexStillRefusesASecondLiveInvoice()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, InitialInvoicingId);
        var seeded = await SeedAsync(connectionString);
        await MigrateToAsync(connectionString, MoveId);
        var order = await InvoicingApiHarness.ScalarAsync<Guid>(
            connectionString, "SELECT order_id FROM invoicing.invoices WHERE id = @id", ("id", seeded.Invoices[0]));

        var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            """
            INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
                order_id, kind, status, idempotency_key, request_json, attempts, order_version, order_changed, created_by, created_at, updated_at)
            VALUES (gen_random_uuid(), @tenant, 'siigo', @connection, interval '24 hours', interval '8 minutes', interval '10 minutes',
                @order, 'Order', 'Pending', 'other-key', '{}', 0, 1, false, gen_random_uuid(), now(), now())
            """,
            ("tenant", seeded.Tenant),
            ("connection", seeded.Connection),
            ("order", order)));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Equal("IX_invoices_tenant_order_kind", refused.ConstraintName);
    }

    [Fact]
    public async Task AnOpenBatchItemAbortsTheMoveAndChangesNothing()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, InitialInvoicingId);
        var seeded = await SeedAsync(connectionString);
        await ExecuteAsync(
            connectionString, "UPDATE siigo.invoice_batch_items SET status = 'Sending' WHERE id = @id", ("id", seeded.Items[1]));
        var before = await InvoicesAsync(connectionString, "siigo.invoices", "siigo_invoice_id", "siigo_total");

        var error = await Record.ExceptionAsync(() => MigrateToAsync(connectionString, MoveId));

        Assert.Equal("P0001", PostgresOf(error)?.SqlState);
        Assert.Equal(before, await InvoicesAsync(connectionString, "siigo.invoices", "siigo_invoice_id", "siigo_total"));
        Assert.True(await ExistsAsync(connectionString, "siigo.invoice_batch_items"));
        Assert.False(await ExistsAsync(connectionString, "invoicing.invoices"));
    }

    [Fact]
    public async Task AnUnrecordedSendOfTheOldRolloutAbortsTheMove()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, InitialInvoicingId);
        var seeded = await SeedAsync(connectionString);
        // Una Pending del despliegue de AddSiigoBackgroundInvoicing: motivo de un envío que salió y sin unanswered_at.
        await ExecuteAsync(
            connectionString,
            "UPDATE siigo.invoices SET error_code = 'siigo.invoice.timeout', unanswered_at = NULL, last_unanswered_at = NULL WHERE id = @id",
            ("id", seeded.Invoices[0]));

        var error = await Record.ExceptionAsync(() => MigrateToAsync(connectionString, MoveId));

        Assert.Equal("P0001", PostgresOf(error)?.SqlState);
        Assert.True(await ExistsAsync(connectionString, "siigo.invoices"));
        Assert.False(await ExistsAsync(connectionString, "invoicing.invoices"));

        // Con el relleno de AddSiigoBackgroundInvoicing corrido antes (lo que la ventana ya pide), la migración pasa.
        await ExecuteAsync(connectionString, SiigoBackfillSql);
        await MigrateToAsync(connectionString, MoveId);

        Assert.True(await ExistsAsync(connectionString, "invoicing.invoices"));
        Assert.False(await ExistsAsync(connectionString, "siigo.invoices"));
    }

    [Fact]
    public async Task RevertingReturnsEveryRowToSiigo()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, InitialInvoicingId);
        await SeedAsync(connectionString);
        await MigrateToAsync(connectionString, MoveId);
        // Una factura emitida después del despliegue: el Down también la devuelve.
        var afterDeploy = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
                order_id, kind, status, idempotency_key, request_json, provider_invoice_id, number, provider_total, attempts, order_version,
                order_changed, created_by, created_at, updated_at)
            VALUES (@id, gen_random_uuid(), 'siigo', gen_random_uuid(), interval '1 hour', interval '2 minutes', interval '3 minutes',
                gen_random_uuid(), 'Order', 'Created', 'key-after', '{}', 'p-1', 'FV-9-1', 50, 1, 1, false, gen_random_uuid(), now(), now())
            """,
            ("id", afterDeploy));
        var movedCounts = await CountsAsync(connectionString, "invoicing.invoices");

        await MigrateToAsync(connectionString, InitialInvoicingId);

        Assert.Equal(movedCounts, await CountsAsync(connectionString, "siigo.invoices"));
        Assert.Equal(
            1L,
            await InvoicingApiHarness.ScalarAsync<long>(
                connectionString, "SELECT count(*) FROM siigo.invoices WHERE id = @id AND siigo_invoice_id = 'p-1' AND siigo_total = 50", ("id", afterDeploy)));
        Assert.Equal(2L, await InvoicingApiHarness.ScalarAsync<long>(connectionString, "SELECT count(*) FROM siigo.invoice_batches"));
        Assert.Equal(4L, await InvoicingApiHarness.ScalarAsync<long>(connectionString, "SELECT count(*) FROM siigo.invoice_batch_items"));
        Assert.False(await ExistsAsync(connectionString, "invoicing.invoices"));
    }

    // Tarjeta 520 (CA-5): el rollback dejaría como de Siigo lo que emitió otro Proveedor de facturación, así que se frena antes de tocar nada.
    [Fact]
    public async Task RevertingStopsWhenAnotherProviderHasInvoices()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, InitialInvoicingId);
        await SeedAsync(connectionString);
        await MigrateToAsync(connectionString, MoveId);
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO invoicing.invoices (id, tenant_id, provider_key, connection_id, stale_after, send_lease, missing_resolution_delay,
                order_id, kind, status, idempotency_key, request_json, provider_invoice_id, number, provider_total, attempts, order_version,
                order_changed, created_by, created_at, updated_at)
            VALUES (gen_random_uuid(), gen_random_uuid(), 'fake', gen_random_uuid(), interval '1 hour', interval '2 minutes',
                interval '3 minutes', gen_random_uuid(), 'Order', 'Created', 'key-fake', '{}', 'p-9', 'FV-9-9', 50, 1, 1, false,
                gen_random_uuid(), now(), now())
            """);
        var rowsBefore = await CountsAsync(connectionString, "invoicing.invoices");

        var error = await Record.ExceptionAsync(() => MigrateToAsync(connectionString, InitialInvoicingId));

        Assert.Equal("P0001", PostgresOf(error)?.SqlState);
        Assert.Contains(" 1 ", PostgresOf(error)!.MessageText, StringComparison.Ordinal);
        await AssertNothingWasRevertedAsync(connectionString, rowsBefore);
    }

    // La misma guarda del Up al revés: un ítem abierto después del despliegue lleva las formas de pago con la forma nueva.
    [Fact]
    public async Task RevertingStopsWithAnOpenBatchItem()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateToAsync(connectionString, InitialInvoicingId);
        var seeded = await SeedAsync(connectionString);
        await MigrateToAsync(connectionString, MoveId);
        await ExecuteAsync(
            connectionString, "UPDATE invoicing.invoice_batch_items SET status = 'Pending' WHERE id = @id", ("id", seeded.Items[1]));
        var rowsBefore = await CountsAsync(connectionString, "invoicing.invoices");

        var error = await Record.ExceptionAsync(() => MigrateToAsync(connectionString, InitialInvoicingId));

        Assert.Equal("P0001", PostgresOf(error)?.SqlState);
        await AssertNothingWasRevertedAsync(connectionString, rowsBefore);
    }

    private static async Task AssertNothingWasRevertedAsync(string connectionString, List<(string Status, string Kind, long Count)> rowsBefore)
    {
        Assert.True(await ExistsAsync(connectionString, "invoicing.invoices"));
        Assert.False(await ExistsAsync(connectionString, "siigo.invoices"));
        Assert.Equal(rowsBefore, await CountsAsync(connectionString, "invoicing.invoices"));
        Assert.Equal(
            0L,
            await InvoicingApiHarness.ScalarAsync<long>(connectionString, "SELECT count(*) FROM invoicing.invoices WHERE provider_key IS NULL"));
    }
}
