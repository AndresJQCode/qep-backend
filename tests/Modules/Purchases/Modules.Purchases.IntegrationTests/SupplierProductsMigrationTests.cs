using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Purchases.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Tarjeta 611, CA-5: la migración que crea <c>purchases.supplier_products</c> siembra el vínculo de la variante propia que creó
/// una compra y que sólo ha venido de un mayorista. No siembra las dudosas y no toca ni borra ninguna fila de las órdenes. La
/// réplica de <c>catalog.product_variants</c> es la que la migración lee por nombre (Catalog migra antes).
/// </summary>
public sealed class SupplierProductsMigrationTests(SupplierProductsMigrationTests.MigratedDatabase database)
    : IClassFixture<SupplierProductsMigrationTests.MigratedDatabase>
{
    private const string MigrationSuffix = "_AddSupplierProducts";

    private const string Tenant = "01900000-0000-7000-8000-00000000d601";
    private const string Wholesaler1 = "01900000-0000-7000-8000-00000000d611";
    private const string Wholesaler2 = "01900000-0000-7000-8000-00000000d612";
    private const string External = "01900000-0000-7000-8000-00000000d613";

    // Variantes propias.
    private const string Created = "01900000-0000-7000-8000-00000000d621";
    private const string FoundByCode = "01900000-0000-7000-8000-00000000d622";
    private const string TwoWholesalers = "01900000-0000-7000-8000-00000000d623";
    private const string TwoSupplierVariants = "01900000-0000-7000-8000-00000000d624";
    private const string SharedSupplierVariantA = "01900000-0000-7000-8000-00000000d625";
    private const string SharedSupplierVariantB = "01900000-0000-7000-8000-00000000d626";
    private const string AlsoBoughtExternally = "01900000-0000-7000-8000-00000000d627";
    private const string Deleted = "01900000-0000-7000-8000-00000000d628";

    // Variantes del mayorista.
    private const string SupplierCreated = "01900000-0000-7000-8000-00000000d631";
    private const string SupplierFoundByCode = "01900000-0000-7000-8000-00000000d632";
    private const string SupplierTwoWholesalers = "01900000-0000-7000-8000-00000000d633";
    private const string SupplierFirstOfTwo = "01900000-0000-7000-8000-00000000d634";
    private const string SupplierSecondOfTwo = "01900000-0000-7000-8000-00000000d635";
    private const string SupplierShared = "01900000-0000-7000-8000-00000000d636";
    private const string SupplierAlsoExternal = "01900000-0000-7000-8000-00000000d637";
    private const string SupplierDeleted = "01900000-0000-7000-8000-00000000d638";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TheMigrationLinksAVariantCreatedByAPurchaseFromASingleWholesaler()
    {
        // El código es el de la orden más reciente (NEW-001), no el de la que creó el producto.
        var seeded = database.Links;
        Assert.Contains($"{Wholesaler1}|{SupplierCreated}|NEW-001|{Created}|false", seeded);
        Assert.Contains(
            $"{Wholesaler1}|{SupplierAlsoExternal}|EXT-001|{AlsoBoughtExternally}|false", seeded);
        Assert.All(seeded, row => Assert.EndsWith("|false", row, StringComparison.Ordinal));
    }

    [Fact]
    public void TheMigrationSkipsTheDoubtfulOnes() =>
        // Sólo las dos variantes seguras: la encontrada por código, la que vino de dos mayoristas, la del mismo mayorista con dos
        // variantes suyas, la variante del mayorista con dos propias y la propia ya borrada quedan sin vínculo.
        Assert.Equal([Created, AlsoBoughtExternally], database.VariantIds.Order().ToList());

    [Fact]
    public async Task TheMigrationLeavesOrdersAndLinesUntouched()
    {
        Assert.Equal(database.OrdersBefore, await FingerprintAsync(database.ConnectionString, "purchase_orders"));
        Assert.Equal(database.LinesBefore, await FingerprintAsync(database.ConnectionString, "purchase_order_lines"));
        Assert.StartsWith("12:", database.LinesBefore, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheMigrationRunsWithoutTheCatalogSchema()
    {
        await using var container = await StartEmptyDatabaseAsync();
        var connectionString = container.GetConnectionString();

        await MigrateWithSeedAsync(connectionString, withCatalogReplica: false);

        Assert.Equal("0", await ScalarAsync(connectionString, "SELECT count(*)::text FROM purchases.supplier_products"));
    }

    // Arranque único de la prueba: migra hasta la versión anterior, siembra (con la réplica de Catalog o sin ella), guarda las huellas
    // de las órdenes ANTES de migrar y migra a la última. Devuelve las huellas.
    private static async Task<(string Orders, string Lines)> MigrateWithSeedAsync(string connectionString, bool withCatalogReplica)
    {
        await using var context = NewContext(connectionString);
        var (migrator, previous) = Migrator(context);
        await migrator.MigrateAsync(previous, Ct);
        if (withCatalogReplica)
        {
            await CreateCatalogReplicaAsync(connectionString);
        }

        await SeedAsync(connectionString);
        var orders = await FingerprintAsync(connectionString, "purchase_orders");
        var lines = await FingerprintAsync(connectionString, "purchase_order_lines");

        await migrator.MigrateAsync(null, Ct);
        return (orders, lines);
    }

    private static (IMigrator Migrator, string Previous) Migrator(PurchasesDbContext context)
    {
        var migrations = context.Database.GetMigrations().ToList();
        var target = migrations.Single(id => id.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        return (context.GetService<IMigrator>(), migrations[migrations.IndexOf(target) - 1]);
    }

    private static PurchasesDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<PurchasesDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", PurchasesDbContext.Schema))
            .Options);

    private static async Task<PostgreSqlContainer> StartEmptyDatabaseAsync()
    {
        var container = new PostgreSqlBuilder(MigratedPostgres.BaseImage)
            .WithDatabase(MigratedPostgres.Database)
            .WithUsername(MigratedPostgres.Username)
            .WithPassword(MigratedPostgres.Password)
            .Build();
        await container.StartWithCleanPoolAsync(Ct);
        return container;
    }

    // La parte de catalog.product_variants que la migración lee por nombre.
    private static Task CreateCatalogReplicaAsync(string connectionString) =>
        ExecuteAsync(
            connectionString,
            $"""
             CREATE SCHEMA catalog;
             CREATE TABLE catalog.product_variants (tenant_id uuid NOT NULL, id uuid NOT NULL);
             INSERT INTO catalog.product_variants (tenant_id, id) VALUES
                 ('{Tenant}', '{Created}'), ('{Tenant}', '{FoundByCode}'), ('{Tenant}', '{TwoWholesalers}'),
                 ('{Tenant}', '{TwoSupplierVariants}'), ('{Tenant}', '{SharedSupplierVariantA}'),
                 ('{Tenant}', '{SharedSupplierVariantB}'), ('{Tenant}', '{AlsoBoughtExternally}');
             """);

    // Doce líneas, cada una en su orden (la fecha de la orden decide cuál es la más reciente).
    private static Task SeedAsync(string connectionString)
    {
        var lines = new List<string>
        {
            // Creada por una compra, una sola variante del mayorista; la orden más reciente trae otro código.
            Line(1, Wholesaler1, Created, SupplierCreated, "OLD-001", created: true, day: 1),
            Line(2, Wholesaler1, Created, SupplierCreated, "NEW-001", created: false, day: 5),
            // Encontrada por código: ninguna línea la creó.
            Line(3, Wholesaler1, FoundByCode, SupplierFoundByCode, "COD-001", created: false, day: 2),
            // Vino de dos mayoristas.
            Line(4, Wholesaler1, TwoWholesalers, SupplierTwoWholesalers, "TWO-001", created: true, day: 2),
            Line(5, Wholesaler2, TwoWholesalers, SupplierTwoWholesalers, "TWO-001", created: false, day: 3),
            // Del mismo mayorista con dos variantes suyas.
            Line(6, Wholesaler1, TwoSupplierVariants, SupplierFirstOfTwo, "VAR-001", created: true, day: 2),
            Line(7, Wholesaler1, TwoSupplierVariants, SupplierSecondOfTwo, "VAR-002", created: false, day: 3),
            // Una variante del mayorista con dos propias.
            Line(8, Wholesaler1, SharedSupplierVariantA, SupplierShared, "SHA-001", created: true, day: 2),
            Line(9, Wholesaler1, SharedSupplierVariantB, SupplierShared, "SHA-001", created: true, day: 3),
            // Comprada también a un proveedor externo (sin variante del mayorista): no quita la certeza.
            Line(10, Wholesaler1, AlsoBoughtExternally, SupplierAlsoExternal, "EXT-001", created: true, day: 2),
            ExternalLine(11, External, AlsoBoughtExternally, "EXT-ABC", day: 4),
            // Creada por una compra, pero la variante propia ya no existe.
            Line(12, Wholesaler1, Deleted, SupplierDeleted, "DEL-001", created: true, day: 2),
        };
        return ExecuteAsync(connectionString, string.Join("\n", lines));
    }

    private static string Line(int n, string supplier, string variant, string supplierVariant, string code, bool created, int day) =>
        $"""
         {OrderInsert(n, supplier, day)}
         INSERT INTO purchases.purchase_order_lines
             (id, order_id, ordinal, variant_id, supplier_variant_id, code, name, tax_rate_percent, created_in_catalog)
         VALUES ('{Id(0x700 + n)}', '{Id(0x600 + n)}', 0, '{variant}', '{supplierVariant}', '{code}', 'Guante {n}', 0, {created.ToString().ToLowerInvariant()});
         """;

    private static string ExternalLine(int n, string supplier, string variant, string code, int day) =>
        $"""
         {OrderInsert(n, supplier, day)}
         INSERT INTO purchases.purchase_order_lines
             (id, order_id, ordinal, variant_id, supplier_variant_id, code, name, tax_rate_percent, created_in_catalog)
         VALUES ('{Id(0x700 + n)}', '{Id(0x600 + n)}', 0, '{variant}', NULL, '{code}', 'Guante {n}', 0, false);
         """;

    private static string OrderInsert(int n, string supplier, int day) =>
        $"""
         INSERT INTO purchases.purchase_orders
             (id, tenant_id, number, supplier_id, currency, status, confirmed_with_changes, created_by_member_id, created_at,
              updated_at, version)
         VALUES ('{Id(0x600 + n)}', '{Tenant}', 'OC-{n:0000}', '{supplier}', 'COP', 'Confirmed', false,
                 '01900000-0000-7000-8000-00000000d6aa', '2026-12-{day:00}T12:00:00Z', '2026-12-{day:00}T12:00:00Z', 1);
         """;

    private static string Id(int n) => $"01900000-0000-7000-8000-00000000{n:x4}";

    private static async Task<IReadOnlyList<string>> LinksAsync(string connectionString) =>
        await RowsAsync(
            connectionString,
            """
            SELECT supplier_id || '|' || supplier_variant_id || '|' || supplier_code || '|' || coalesce(variant_id::text, '') || '|'
                   || (new_product_name IS NOT NULL OR new_product_code IS NOT NULL)::text
            FROM purchases.supplier_products
            """);

    private static async Task<IReadOnlyList<string>> VariantIdsAsync(string connectionString) =>
        await RowsAsync(connectionString, "SELECT variant_id::text FROM purchases.supplier_products");

    private static async Task<string> FingerprintAsync(string connectionString, string table) =>
        await ScalarAsync(
            connectionString,
            $"""
             SELECT count(*)::text || ':' || coalesce(md5(string_agg(row_data::text, '|' ORDER BY row_data::text)), '')
             FROM purchases.{table} row_data
             """);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<IReadOnlyList<string>> RowsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>
    /// Un contenedor por clase: migra, siembra y guarda lo que las tres pruebas de lectura comparan (las huellas de las órdenes
    /// se toman antes de migrar).
    /// </summary>
    public sealed class MigratedDatabase : IAsyncLifetime
    {
        private PostgreSqlContainer? _container;

        public string ConnectionString =>
            _container?.GetConnectionString() ?? throw new InvalidOperationException("The database has not been started.");

        public string OrdersBefore { get; private set; } = string.Empty;

        public string LinesBefore { get; private set; } = string.Empty;

        public IReadOnlyList<string> Links { get; private set; } = [];

        public IReadOnlyList<string> VariantIds { get; private set; } = [];

        public async ValueTask InitializeAsync()
        {
            _container = await StartEmptyDatabaseAsync();
            (OrdersBefore, LinesBefore) = await MigrateWithSeedAsync(ConnectionString, withCatalogReplica: true);
            Links = await LinksAsync(ConnectionString);
            VariantIds = await VariantIdsAsync(ConnectionString);
        }

        public async ValueTask DisposeAsync()
        {
            if (_container is not null)
            {
                await _container.DisposeAsync();
            }
        }
    }
}
