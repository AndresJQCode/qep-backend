using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Purchases.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Tarjeta 615, CA-2: la migración que agrega el costo, la preferencia y la versión a <c>purchases.supplier_products</c> y permite
/// los proveedores externos. Siembra como preferido el vínculo más antiguo de cada variante propia, no pisa ningún valor guardado y
/// deja las restricciones nuevas en pie. Se migra hasta la versión anterior, se siembra con el esquema de antes y se migra a la última.
/// </summary>
public sealed class ProductSuppliersMigrationTests(ProductSuppliersMigrationTests.MigratedDatabase database)
    : IClassFixture<ProductSuppliersMigrationTests.MigratedDatabase>
{
    private const string MigrationSuffix = "_AddProductSuppliers";

    private const string Tenant = "01900000-0000-7000-8000-00000000e601";
    private const string Wholesaler1 = "01900000-0000-7000-8000-00000000e611";
    private const string Wholesaler2 = "01900000-0000-7000-8000-00000000e612";

    // Variantes propias.
    private const string TwoLinks = "01900000-0000-7000-8000-00000000e621";
    private const string OneLink = "01900000-0000-7000-8000-00000000e622";

    // Ids de los vínculos: el orden del id desempata cuando coincide la fecha.
    private const string OldestOfTwo = "01900000-0000-7000-8000-00000000e631";
    private const string NewestOfTwo = "01900000-0000-7000-8000-00000000e632";
    private const string OnlyOne = "01900000-0000-7000-8000-00000000e633";
    private const string Pending = "01900000-0000-7000-8000-00000000e634";
    private const string SameDateFirst = "01900000-0000-7000-8000-00000000e635";
    private const string SameDateSecond = "01900000-0000-7000-8000-00000000e636";

    private const string SameDateVariant = "01900000-0000-7000-8000-00000000e623";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TheOldestLinkOfEachVariantBecomesPreferred() =>
        // Dos vínculos de una variante y uno pendiente: queda marcado sólo el más antiguo; el único de otra variante también; entre
        // dos de la misma fecha decide el id; y el pendiente (sin variante) nunca.
        Assert.Equal(
            [OldestOfTwo, OnlyOne, SameDateFirst],
            database.PreferredIds.Order(StringComparer.Ordinal).ToList());

    [Fact]
    public void ExistingLinksKeepTheirData()
    {
        Assert.Equal(database.LinksBefore, database.LinksAfter);
        Assert.StartsWith("6:", database.LinksBefore, StringComparison.Ordinal);
        // Ninguna con costo (0), ningún pendiente preferido (0) y las seis en la versión 1: la migración no inventa nada que una
        // persona no haya escrito.
        Assert.Equal("0|0|6", database.CostAndVersionSummary);
    }

    [Fact]
    public async Task AnExternalLinkIsStoredWithoutASupplierVariant()
    {
        await ExecuteAsync(
            database.ConnectionString,
            $"""
             INSERT INTO purchases.supplier_products
                 (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, unit_cost, currency, is_preferred,
                  version, created_at, updated_at)
             VALUES ('01900000-0000-7000-8000-00000000e641', '{Tenant}', '01900000-0000-7000-8000-00000000e613', NULL, NULL,
                     '{OneLink}', 12500.00, 'COP', false, 1, now(), now())
             """);

        Assert.Equal(
            "1",
            await ScalarAsync(
                database.ConnectionString,
                "SELECT count(*)::text FROM purchases.supplier_products WHERE supplier_variant_id IS NULL"));
    }

    [Fact]
    public async Task TheNewRestrictionsHold()
    {
        // Costo sin moneda, costo no positivo, preferido sin variante, y ni variante del proveedor ni variante propia.
        await AssertRejectedAsync("unit_cost, currency", "12500.00, NULL", "01900000-0000-7000-8000-00000000e651", "CK_supplier_products_cost");
        await AssertRejectedAsync("unit_cost, currency", "0, 'COP'", "01900000-0000-7000-8000-00000000e652", "CK_supplier_products_cost");
        await AssertRejectedAsync(
            "new_product_name, new_product_code, is_preferred",
            "'Guante', 'G-1', true",
            "01900000-0000-7000-8000-00000000e653",
            "CK_supplier_products_preferred",
            variantId: "NULL",
            supplierVariantId: "'01900000-0000-7000-8000-00000000e661'");
        await AssertRejectedAsync(
            "unit_cost, currency",
            "10, 'COP'",
            "01900000-0000-7000-8000-00000000e654",
            "CK_supplier_products_external",
            variantId: "NULL",
            supplierVariantId: "NULL");
        // Un segundo preferido de la misma variante choca en el índice único parcial.
        await AssertRejectedAsync(
            "is_preferred",
            "true",
            "01900000-0000-7000-8000-00000000e655",
            "IX_supplier_products_tenant_preferred",
            variantId: $"'{TwoLinks}'",
            supplierVariantId: "'01900000-0000-7000-8000-00000000e662'");
    }

    [Fact]
    public async Task TheMigrationRunsOnAnEmptyTable()
    {
        await using var container = await StartEmptyDatabaseAsync();
        var connectionString = container.GetConnectionString();

        await MigrateWithSeedAsync(connectionString, seed: false);

        Assert.Equal("0", await ScalarAsync(connectionString, "SELECT count(*)::text FROM purchases.supplier_products"));
    }

    private async Task AssertRejectedAsync(
        string extraColumns,
        string extraValues,
        string id,
        string constraint,
        string variantId = $"'{OneLink}'",
        string supplierVariantId = "NULL")
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            database.ConnectionString,
            $"""
             INSERT INTO purchases.supplier_products
                 (id, tenant_id, supplier_id, supplier_variant_id, variant_id, {extraColumns}, created_at, updated_at)
             VALUES ('{id}', '{Tenant}', '01900000-0000-7000-8000-00000000e613', {supplierVariantId}, {variantId}, {extraValues},
                     now(), now())
             """));
        Assert.Equal(constraint, error.ConstraintName);
    }

    // Migra hasta la versión anterior, siembra con el esquema de antes (si se pide), guarda la huella de las columnas viejas ANTES
    // de migrar y migra a la última. Devuelve la huella.
    private static async Task<string> MigrateWithSeedAsync(string connectionString, bool seed)
    {
        await using var context = NewContext(connectionString);
        var (migrator, previous) = Migrator(context);
        await migrator.MigrateAsync(previous, Ct);
        if (seed)
        {
            await SeedAsync(connectionString);
        }

        var before = await OldColumnsFingerprintAsync(connectionString);
        await migrator.MigrateAsync(null, Ct);
        return before;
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

    // Seis vínculos con el esquema de antes: dos de una variante (el de la fecha más vieja y otro posterior), el único de otra,
    // un pendiente y dos de la misma fecha para una tercera variante (decide el id).
    private static Task SeedAsync(string connectionString) =>
        ExecuteAsync(
            connectionString,
            $"""
             INSERT INTO purchases.supplier_products
                 (id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, new_product_name, new_product_code,
                  created_at, updated_at)
             VALUES
                 ('{NewestOfTwo}', '{Tenant}', '{Wholesaler2}', '01900000-0000-7000-8000-00000000e671', 'B-1', '{TwoLinks}', NULL, NULL,
                  '2026-12-10T10:00:00Z', '2026-12-10T10:00:00Z'),
                 ('{OldestOfTwo}', '{Tenant}', '{Wholesaler1}', '01900000-0000-7000-8000-00000000e672', 'A-1', '{TwoLinks}', NULL, NULL,
                  '2026-12-01T10:00:00Z', '2026-12-05T10:00:00Z'),
                 ('{OnlyOne}', '{Tenant}', '{Wholesaler1}', '01900000-0000-7000-8000-00000000e673', 'A-2', '{OneLink}', NULL, NULL,
                  '2026-12-03T10:00:00Z', '2026-12-03T10:00:00Z'),
                 ('{Pending}', '{Tenant}', '{Wholesaler1}', '01900000-0000-7000-8000-00000000e674', 'A-3', NULL, 'Guante nuevo', 'G-1',
                  '2026-12-02T10:00:00Z', '2026-12-02T10:00:00Z'),
                 ('{SameDateSecond}', '{Tenant}', '{Wholesaler2}', '01900000-0000-7000-8000-00000000e675', 'B-2', '{SameDateVariant}', NULL, NULL,
                  '2026-12-04T10:00:00Z', '2026-12-04T10:00:00Z'),
                 ('{SameDateFirst}', '{Tenant}', '{Wholesaler1}', '01900000-0000-7000-8000-00000000e676', 'A-4', '{SameDateVariant}', NULL, NULL,
                  '2026-12-04T10:00:00Z', '2026-12-04T10:00:00Z');
             """);

    // Las columnas que existían antes de la migración, enteras, para compararlas byte por byte después.
    private static async Task<string> OldColumnsFingerprintAsync(string connectionString) =>
        await ScalarAsync(
            connectionString,
            """
            SELECT count(*)::text || ':' || coalesce(md5(string_agg(
                concat_ws('|', id, tenant_id, supplier_id, supplier_variant_id, supplier_code, variant_id, new_product_name,
                          new_product_code, created_at, updated_at), '#' ORDER BY id)), '')
            FROM purchases.supplier_products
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

    /// <summary>Un contenedor por clase: migra, siembra y guarda lo que las pruebas de lectura comparan.</summary>
    public sealed class MigratedDatabase : IAsyncLifetime
    {
        private PostgreSqlContainer? _container;

        public string ConnectionString =>
            _container?.GetConnectionString() ?? throw new InvalidOperationException("The database has not been started.");

        public string LinksBefore { get; private set; } = string.Empty;

        public string LinksAfter { get; private set; } = string.Empty;

        public IReadOnlyList<string> PreferredIds { get; private set; } = [];

        public string CostAndVersionSummary { get; private set; } = string.Empty;

        public async ValueTask InitializeAsync()
        {
            _container = await StartEmptyDatabaseAsync();
            LinksBefore = await MigrateWithSeedAsync(ConnectionString, seed: true);
            LinksAfter = await OldColumnsFingerprintAsync(ConnectionString);
            PreferredIds = await RowsAsync(ConnectionString, "SELECT id::text FROM purchases.supplier_products WHERE is_preferred");
            CostAndVersionSummary = await ScalarAsync(
                ConnectionString,
                """
                SELECT count(*) FILTER (WHERE unit_cost IS NOT NULL OR currency IS NOT NULL)::text || '|'
                    || count(*) FILTER (WHERE is_preferred AND variant_id IS NULL)::text || '|'
                    || count(*) FILTER (WHERE version = 1)::text
                FROM purchases.supplier_products
                """);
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
