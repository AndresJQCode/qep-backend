using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Infrastructure.Persistence;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddOperatingProfile</c> (spec 2026-12-07 §8): aditiva. Su <c>Up</c> sólo crea la tabla de versiones con sus
/// <c>CHECK</c>, índices y FK a bodega, y suma tres columnas <c>boolean NOT NULL DEFAULT false</c> a <c>variant_profiles</c>: los perfiles
/// que ya existían quedan intactos y en <c>false</c>.</summary>
public sealed class OperatingProfileMigrationTests
{
    private const string TableConstraints = """
        SELECT string_agg(conname, '|' ORDER BY conname) FROM pg_constraint
        WHERE conrelid = 'wms.operating_profile_versions'::regclass AND contype IN ('c', 'f')
        """;

    private const string ProfileFingerprint = """
        SELECT count(*) || '|' || coalesce(md5(string_agg(
            concat_ws(',', tenant_id, variant_id, product_id, base_uom, base_uom_precision, tracking, tracks_expiry, weight_kg, version),
            ';' ORDER BY variant_id)), '')
        FROM wms.variant_profiles
        """;

    // Host propio: migra la base.
    [Fact]
    public async Task TheUpOnlyAddsAndExistingVariantProfilesReadFalse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // Bodega de antes de la migración.
        await ArrangeAsync(database, factory);
        var existing = 0L;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var migrator = context.GetService<IMigrator>();
            var migrations = context.Database.GetMigrations().ToList();
            var target = migrations.Single(m => m.EndsWith("_AddOperatingProfile", StringComparison.Ordinal));
            var previous = migrations[migrations.IndexOf(target) - 1];

            // El Down quita la tabla y las tres columnas (sólo corre en un rollback manual). El perfil de variante sigue ahí: se
            // fotografía sin las columnas nuevas y subir otra vez corre el Up real sobre ese dato.
            await migrator.MigrateAsync(previous, TestContext.Current.CancellationToken);
            Assert.Null(await ScalarAsync<string>(database, "SELECT to_regclass('wms.operating_profile_versions')::text"));
            Assert.Equal(
                0L,
                await ScalarAsync<long>(
                    database,
                    "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'wms' AND table_name = 'variant_profiles' "
                    + "AND column_name IN ('is_fragile', 'is_bulky', 'special_handling')"));
            // Un perfil de variante con las columnas de antes (sin las tres nuevas), como el que ya existe en producción.
            await ExecuteAsync(
                database,
                """
                INSERT INTO wms.variant_profiles
                    (tenant_id, variant_id, product_id, base_uom, base_uom_precision, tracking, tracks_expiry, weight_kg, version, created_at, updated_at)
                VALUES (@tenant, @variant, @product, 'UND', 0, 'None', false, 1.5, 3, now(), now())
                """,
                ("tenant", Guid.Parse(TenantId)),
                ("variant", Guid.CreateVersion7()),
                ("product", Guid.CreateVersion7()));
            var before = await ScalarAsync<string>(database, ProfileFingerprint);
            existing = await ScalarAsync<long>(database, "SELECT count(*) FROM wms.variant_profiles");
            Assert.True(existing > 0, before);

            await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
            Assert.Equal(before, await ScalarAsync<string>(database, ProfileFingerprint));
        }

        // Los perfiles que ya existían quedan en false; las columnas son boolean NOT NULL DEFAULT false.
        Assert.Equal(
            existing,
            await ScalarAsync<long>(
                database, "SELECT count(*) FROM wms.variant_profiles WHERE NOT is_fragile AND NOT is_bulky AND NOT special_handling"));
        Assert.Equal(
            "boolean:NO:false|boolean:NO:false|boolean:NO:false",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(data_type || ':' || is_nullable || ':' || column_default, '|' ORDER BY column_name)
                FROM information_schema.columns
                WHERE table_schema = 'wms' AND table_name = 'variant_profiles'
                  AND column_name IN ('is_fragile', 'is_bulky', 'special_handling')
                """));

        // La tabla nueva nace vacía, con sus CHECK y la FK a bodega a mano (RESTRICT).
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
        Assert.Equal(
            "CK_operating_profile_versions_number|CK_operating_profile_versions_profile|CK_operating_profile_versions_stamps|"
            + "CK_operating_profile_versions_status|FK_operating_profile_versions_warehouse",
            await ScalarAsync<string>(database, TableConstraints));
        Assert.Equal(
            "r",
            await ScalarAsync<string>(
                database,
                "SELECT confdeltype::text FROM pg_constraint WHERE conname = 'FK_operating_profile_versions_warehouse' "
                + "AND conrelid = 'wms.operating_profile_versions'::regclass"));

        // Una sola activa por bodega: el índice parcial lo hace cumplir la base, y el número es único por bodega.
        Assert.Equal(
            "true",
            await ScalarAsync<string>(
                database, "SELECT indisunique::text FROM pg_index WHERE indexrelid = 'wms.\"IX_operating_profile_versions_active\"'::regclass"));
        Assert.Contains(
            "status",
            await ScalarAsync<string>(database, "SELECT indexdef FROM pg_indexes WHERE indexname = 'IX_operating_profile_versions_active'"));
        Assert.Equal(
            "true",
            await ScalarAsync<string>(
                database, "SELECT indisunique::text FROM pg_index WHERE indexrelid = 'wms.\"IX_operating_profile_versions_number\"'::regclass"));

        var warehouse = await ScalarAsync<Guid>(database, "SELECT id FROM wms.warehouses LIMIT 1");
        var tenant = await ScalarAsync<Guid>(database, "SELECT tenant_id FROM wms.warehouses LIMIT 1");
        const string Insert = """
            INSERT INTO wms.operating_profile_versions
                (id, tenant_id, warehouse_id, number, status, profile, created_by, created_at, activated_by, activated_at, version)
            VALUES (@id, @t, @w, @n, 'Active', '{}'::jsonb, @by, now(), @by, now(), 1)
            """;
        await ExecuteAsync(
            database, Insert, ("id", Guid.CreateVersion7()), ("t", tenant), ("w", warehouse), ("n", 1), ("by", Guid.CreateVersion7()));
        await Assert.ThrowsAnyAsync<Exception>(() => ExecuteAsync(
            database, Insert, ("id", Guid.CreateVersion7()), ("t", tenant), ("w", warehouse), ("n", 2), ("by", Guid.CreateVersion7())));
        await Assert.ThrowsAnyAsync<Exception>(() => ExecuteAsync(
            database, Insert, ("id", Guid.CreateVersion7()), ("t", tenant), ("w", Guid.CreateVersion7()), ("n", 1), ("by", Guid.CreateVersion7())));
    }

    /// <summary><c>AddOperatingProfileFingerprint</c> (spec 2026-12-07 de la simulación §2.10): dos columnas nulables y un <c>CHECK</c> que
    /// las filas de antes (y las que escriba un pod viejo durante el rollout) cumplen.</summary>
    [Fact]
    public async Task TheFingerprintMigrationOnlyAddsNullableColumns()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        using var manager = CreateManager(factory);
        using var client = OperatingProfileTestSupport.CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        Assert.Equal(
            "engine_version:character varying:16:YES|profile_fingerprint:character varying:10:YES",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(column_name || ':' || data_type || ':' || character_maximum_length || ':' || is_nullable, '|' ORDER BY column_name)
                FROM information_schema.columns
                WHERE table_schema = 'wms' AND table_name = 'operating_profile_versions'
                  AND column_name IN ('profile_fingerprint', 'engine_version')
                """));
        Assert.Contains("FK_operating_profile_versions_warehouse", await ScalarAsync<string>(database, TableConstraints), StringComparison.Ordinal);

        // Como la dejaría un pod viejo: sin las columnas nuevas y sin estrategia en el jsonb.
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.operating_profile_versions
                (id, tenant_id, warehouse_id, number, status, profile, created_by, created_at, activated_by, activated_at, version)
            VALUES (@id, @t, @w, 1, 'Active',
                '{"overrides":{},"cutoffTimes":[],"cutoffMarginMin":0,"maxGroupWaitMin":0,"pickFromLocationTypes":["Bin"],"allocation":"Fifo",
                  "equipmentIds":[],"sorting":null,"operators":[],"rules":[],"splitPolicy":"SplitAny","goals":[]}'::jsonb,
                @by, now(), @by, now(), 1)
            """,
            ("id", Guid.CreateVersion7()),
            ("t", Guid.Parse(TenantId)),
            ("w", warehouse.Id),
            ("by", Guid.CreateVersion7()));

        var reading = await OperatingProfileTestSupport.ReadProfileAsync(client, warehouse.Id);

        var active = reading.GetProperty("active");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, active.GetProperty("fingerprint").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, active.GetProperty("engineVersion").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, active.GetProperty("profile").GetProperty("strategy").ValueKind);
        var version = reading.GetProperty("versions")[0];
        Assert.Equal(System.Text.Json.JsonValueKind.Null, version.GetProperty("fingerprint").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, version.GetProperty("engineVersion").ValueKind);

        var rejected = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecuteAsync(
            database, "UPDATE wms.operating_profile_versions SET profile_fingerprint = 'PRM-abc123', engine_version = '1.0.0'"));
        Assert.Equal("23514", rejected.SqlState);
        Assert.Equal("CK_operating_profile_versions_fingerprint", rejected.ConstraintName);
    }
}
