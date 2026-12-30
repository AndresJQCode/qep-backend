using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.Infrastructure.Persistence.Migrations;
using Npgsql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

// Base propia: se llena con volumen y se le calculan estadísticas.
public sealed class StockSummaryPlanTests
{
    private const int Tenants = 50;
    private const int VariantsPerTenant = 2_000;
    private const int DemandsPerTenant = 4_000;
    private const int QueriedTenant = 7;
    private const int QueriedVariants = 20;
    private const int BinsPerTenant = 4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // La consulta de OwnStockReader (Bootstrapper): lo que la vista tiene que poder resolver sin leer saldos de otros.
    private const string OwnStockQuery = """
        SELECT s.variant_id, sum(s.on_hand), sum(s.available)
        FROM wms.v_stock_summary s
        JOIN wms.owners o ON o.id = s.owner_id AND o.tenant_id = s.tenant_id
        WHERE s.tenant_id = @tenant AND o.kind = 'Self' AND s.variant_id = ANY(@variants)
        GROUP BY s.variant_id
        """;

    // Tarjeta 945: con 400 000 saldos en 50 tenants, pedir 20 variantes de uno sólo lee las suyas. No afirma tiempos.
    [Fact]
    public async Task TheOwnStockQueryReadsOnlyTheRequestedVariants()
    {
        await using var database = await StartDatabaseAsync();
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await SeedVolumeAsync(connection);

        await using var explain = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + OwnStockQuery, connection);
        explain.Parameters.AddWithValue("tenant", IdOf($"t{QueriedTenant}"));
        explain.Parameters.AddWithValue(
            "variants", Enumerable.Range(1, QueriedVariants).Select(n => IdOf($"v{QueriedTenant}-{n}")).ToArray());
        using var plan = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(Ct))!);
        var root = plan.RootElement[0];

        var summary = new StringBuilder();
        Summarize(root.GetProperty("Plan"), 0, summary);
        summary.Append(CultureInfo.InvariantCulture, $"Execution Time: {root.GetProperty("Execution Time").GetDouble()} ms");
        TestContext.Current.TestOutputHelper!.WriteLine(summary.ToString());

        // 20 variantes por sus 4 bins son 80 saldos; hasta 10 veces eso, el plan sigue sin recorrer el tenant (8 000).
        Assert.InRange(RowsRead(root.GetProperty("Plan"), "stock_balances"), QueriedVariants * BinsPerTenant, 800);
        Assert.InRange(RowsRead(root.GetProperty("Plan"), "reservations"), 1, 800);
    }

    // La vista reescrita dice lo mismo que la anterior, con las mismas columnas: se baja la migración, se guarda lo que daba y se sube.
    [Fact]
    public async Task TheRewrittenViewKeepsColumnsAndRows()
    {
        // Base vacía, como toda prueba de migración: la migra el arranque del host y no la plantilla.
        await using var database = await StartEmptyDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory);
        await SeedLedgerAsync(database, factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
        var migrator = context.GetService<IMigrator>();
        var rewritten = "_" + nameof(ReadStockSummaryInOnePass);
        var current = context.Database.GetMigrations().Single(m => m.EndsWith(rewritten, StringComparison.Ordinal));
        var previous = context.Database.GetMigrations().TakeWhile(m => m != current).Last();

        await migrator.MigrateAsync(previous, Ct);
        await ExecuteAsync(database, "CREATE TABLE public.previous_summary AS SELECT * FROM wms.v_stock_summary");
        var columns = await ColumnsAsync(database);
        await migrator.MigrateAsync(current, Ct);

        Assert.Equal(columns, await ColumnsAsync(database));
        // Con saldo, sólo demanda y los dos: si la siembra quedara vacía, comparar no probaría nada.
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM public.previous_summary WHERE on_hand = 0 AND reserved = 2"));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM public.previous_summary WHERE on_hand > 0 AND reserved = 7"));
        foreach (var difference in new[]
        {
            "SELECT * FROM public.previous_summary EXCEPT ALL SELECT * FROM wms.v_stock_summary",
            "SELECT * FROM wms.v_stock_summary EXCEPT ALL SELECT * FROM public.previous_summary",
        })
        {
            Assert.Equal(0L, await ScalarAsync<long>(database, $"SELECT count(*) FROM ({difference}) d"));
        }
    }

    private static Task<string> ColumnsAsync(TestDatabase database) =>
        ScalarAsync<string>(
            database,
            """
            SELECT string_agg(column_name || ':' || data_type, ',' ORDER BY ordinal_position)
            FROM information_schema.columns WHERE table_schema = 'wms' AND table_name = 'v_stock_summary'
            """);

    // Por el ledger: disponible, recibido, en cuarentena y en tránsito (con sus contrapartidas virtuales), una asignación, y demanda
    // abierta de una variante con saldo y de otra sin él.
    private static async Task SeedLedgerAsync(TestDatabase database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        const StockStatus available = StockStatus.Available;
        await PostAsync(factory, Batch(
            s,
            Entry(s, s.Supplier, available, s.BinA, available, 10),
            Entry(s, s.Supplier, available, s.Receiving, StockStatus.Received, 5),
            Entry(s, s.Supplier, available, s.BinA, StockStatus.Quarantine, 2),
            Entry(s, s.Supplier, available, s.Transit, available, 3)));

        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var demands = scope.ServiceProvider.GetRequiredService<IDemandReservations>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        scope.ServiceProvider.GetRequiredService<IOutboundReservations>().AddLocated(Reservation.OpenLocated(
            s.TenantId, s.OwnerId, s.WarehouseId, s.VariantId, s.BinA, null, 4, InventoryDocumentTypes.Order, Guid.CreateVersion7(),
            Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<IInventoryLedger>().PostAsync(
            new LedgerBatch(
                s.TenantId, Guid.CreateVersion7(), Guid.NewGuid().ToString(),
                new LedgerActor(Guid.Parse(SubjectId), LedgerActorType.Human, null), [],
                [new ReservationShift(new StockKey(s.OwnerId, s.BinA, s.VariantId, null, available), 4)]),
            Ct);
        foreach (var (variantId, quantity) in new[] { (s.VariantId, 3m), (Guid.CreateVersion7(), 2m) })
        {
            await demands.OpenAsync(
                new DemandLine(
                    s.TenantId, s.OwnerId, variantId, quantity, InventoryDocumentTypes.Order, Guid.CreateVersion7(), Guid.CreateVersion7()),
                s.WarehouseId,
                Ct);
        }

        await demands.EnqueueChangesAsync(Ct);
        await unitOfWork.SaveChangesAsync(Ct);
    }

    // 50 tenants, cada uno con un dueño propio, 2 bodegas con 2 bins, 2 000 variantes con 10 unidades por bin y 4 000 reservas de
    // demanda, una de cada cinco abierta. Sin las filas que las FK piden (session_replication_role = replica).
    private static async Task SeedVolumeAsync(NpgsqlConnection connection)
    {
        await RunAsync(connection, "SET session_replication_role = replica");
        await RunAsync(connection, $"""
            INSERT INTO wms.owners (id, tenant_id, kind, name, is_active, version, created_at, updated_at)
            SELECT md5('o' || t)::uuid, md5('t' || t)::uuid, 'Self', 'Propio', true, 1, now(), now()
            FROM generate_series(1, {Tenants}) t
            """);
        await RunAsync(connection, $"""
            INSERT INTO wms.locations
                (id, tenant_id, warehouse_id, kind, role, status, code, path, is_virtual, allows_picking, allows_storage,
                 putaway_priority, version, created_at, updated_at)
            SELECT md5('l' || t || '-' || b)::uuid, md5('t' || t)::uuid, md5('w' || t || '-' || (b % 2))::uuid, 'Bin', 'Picking',
                   'Active', 'B-' || b, 'B-' || b, false, true, true, 0, 1, now(), now()
            FROM generate_series(1, {Tenants}) t, generate_series(1, {BinsPerTenant}) b
            """);
        await RunAsync(connection, $"""
            INSERT INTO wms.stock_balances
                (tenant_id, owner_id, warehouse_id, location_id, variant_id, status, on_hand, reserved, allows_negative, version,
                 updated_at)
            SELECT md5('t' || t)::uuid, md5('o' || t)::uuid, md5('w' || t || '-' || (b % 2))::uuid, md5('l' || t || '-' || b)::uuid,
                   md5('v' || t || '-' || v)::uuid, 'Available', 10, 0, false, 1, now()
            FROM generate_series(1, {Tenants}) t, generate_series(1, {VariantsPerTenant}) v, generate_series(1, {BinsPerTenant}) b
            """);
        await RunAsync(connection, $"""
            INSERT INTO wms.reservations
                (id, tenant_id, owner_id, warehouse_id, variant_id, quantity, demand_type, demand_id, demand_line_id, status,
                 created_at)
            SELECT md5('r' || t || '-' || n)::uuid, md5('t' || t)::uuid, md5('o' || t)::uuid, md5('w' || t || '-' || (n % 2))::uuid,
                   md5('v' || t || '-' || ((n - 1) % {VariantsPerTenant} + 1))::uuid, 1, 'Order', md5('d' || t || '-' || n)::uuid,
                   md5('dl' || t || '-' || n)::uuid, CASE WHEN n % 5 = 0 THEN 'Open' ELSE 'Released' END, now()
            FROM generate_series(1, {Tenants}) t, generate_series(1, {DemandsPerTenant}) n
            """);
        await RunAsync(connection, "SET session_replication_role = origin");
        await RunAsync(connection, "ANALYZE wms.owners, wms.locations, wms.stock_balances, wms.reservations");
    }

    // El mismo id que md5(texto)::uuid en PostgreSQL.
    private static Guid IdOf(string text) =>
#pragma warning disable CA5351 // Sólo arma ids de prueba iguales a los del SQL.
        new(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(text)), bigEndian: true);
#pragma warning restore CA5351

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync(Ct);
    }

    // Filas leídas de una tabla: las que salen de cada nodo y las que descarta, por sus vueltas. Sin las descartadas, un recorrido
    // completo con filtro pasaría.
    private static double RowsRead(JsonElement node, string table)
    {
        var own = node.TryGetProperty("Relation Name", out var relation) && relation.GetString() == table
            ? (Number(node, "Actual Rows") + Number(node, "Rows Removed by Filter") + Number(node, "Rows Removed by Index Recheck"))
                * Number(node, "Actual Loops")
            : 0;
        return node.TryGetProperty("Plans", out var children)
            ? own + children.EnumerateArray().Sum(child => RowsRead(child, table))
            : own;
    }

    private static double Number(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) ? value.GetDouble() : 0;

    private static void Summarize(JsonElement node, int depth, StringBuilder summary)
    {
        summary.Append(' ', depth * 2).Append(node.GetProperty("Node Type").GetString());
        foreach (var name in new[] { "Relation Name", "Index Name", "Subplan Name" })
        {
            if (node.TryGetProperty(name, out var value))
            {
                summary.Append(' ').Append(value.GetString());
            }
        }

        summary.AppendLine(
            CultureInfo.InvariantCulture,
            $" rows={Number(node, "Actual Rows")} removed={Number(node, "Rows Removed by Filter")} loops={Number(node, "Actual Loops")}");
        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                Summarize(child, depth + 1, summary);
            }
        }
    }
}
