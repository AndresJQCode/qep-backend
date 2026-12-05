using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddWarehouseCountry</c> (spec 2026-12-05, país de la bodega §4.5): aditiva. La fila que inserta un pod viejo
/// sin nombrar las columnas nuevas nace colombiana y sin ciudad escrita ni región (criterio 11).</summary>
public sealed class WarehouseCountryMigrationTests
{
    [Fact]
    public async Task AWarehouseInsertedByAnOldPodIsColombian()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        Assert.Equal(
            "city_name:character varying:YES:120:|country:character varying:NO:2:'CO'::character varying|region_id:uuid:YES::",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(
                    column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(character_maximum_length::text, '') || ':'
                    || coalesce(column_default, ''), '|' ORDER BY column_name)
                FROM information_schema.columns
                WHERE table_schema = 'wms' AND table_name = 'warehouses' AND column_name IN ('country', 'city_name', 'region_id')
                """));

        // Las columnas que conoce el código anterior a esta migración, ni una más.
        var id = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.warehouses (id, tenant_id, code, name, city_id, is_active, version, created_at, updated_at)
            VALUES (@id, @tenant, 'VIEJO', 'Bodega de un pod viejo', NULL, true, 1, @now, @now)
            """,
            ("id", id),
            ("tenant", Guid.Parse(TenantId)),
            ("now", now));

        Assert.Equal(
            "CO|true|true",
            await ScalarAsync<string>(
                database,
                "SELECT country || '|' || (city_name IS NULL) || '|' || (region_id IS NULL) FROM wms.warehouses WHERE id = @id",
                ("id", id)));
    }
}
