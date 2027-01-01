using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.Infrastructure.Persistence.Migrations;

namespace Modules.Wms.UnitTests;

/// <summary>El modelo de EF de Wms contra su snapshot, sin abrir una base: ningún cambio de modelo queda sin migración (mismo
/// criterio que <c>StorageDbContextMappingTests</c>).</summary>
public sealed class WmsDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);

        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public void AnRfidTagIsOnePerTenantAndEpc()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var tag = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(RfidTag))!;

        var index = tag.GetIndexes().Single(found => found.GetDatabaseName() == "IX_rfid_tags_tenant_epc");

        Assert.True(index.IsUnique);
        Assert.Equal(["tenant_id", "epc"], index.Properties.Select(property => property.GetColumnName()));
        Assert.Contains("CK_rfid_tags_epc", tag.GetCheckConstraints().Select(check => check.Name));
    }

    // La migración es aditiva: un pod viejo atiende contra el esquema nuevo sin enterarse.
    [Fact]
    public void AddRfidTagsOnlyAddsItsTable()
    {
        var operations = new AddRfidTags().UpOperations;

        Assert.Equal(2, operations.Count);
        Assert.Equal("rfid_tags", Assert.IsType<CreateTableOperation>(operations[0]).Name);
        Assert.Equal("rfid_tags", Assert.IsType<CreateIndexOperation>(operations[1]).Table);
    }

    // Tarjeta 974: una línea por variante, los cinco estados, y la estantería con conteos no se borra.
    [Fact]
    public void ARfidCountKeepsOneLinePerVariant()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var count = model.FindEntityType(typeof(RfidCount))!;
        var line = model.FindEntityType(typeof(RfidCountLine))!;

        var index = line.GetIndexes().Single(found => found.GetDatabaseName() == "IX_rfid_count_lines_count_variant");
        Assert.True(index.IsUnique);
        Assert.Equal(["rfid_count_id", "variant_id"], index.Properties.Select(property => property.GetColumnName()));

        var status = line.GetCheckConstraints().Single(check => check.Name == "CK_rfid_count_lines_status").Sql;
        foreach (var name in new[] { "Matches", "Differs", "Untagged", "Unexpected", "SerialTracked" })
        {
            Assert.Contains($"'{name}'", status, StringComparison.Ordinal);
        }

        var keys = count.GetForeignKeys().Concat(line.GetForeignKeys())
            .ToDictionary(key => key.GetConstraintName()!, key => key.DeleteBehavior);
        Assert.Equal(DeleteBehavior.Restrict, keys["FK_rfid_counts_warehouse"]);
        Assert.Equal(DeleteBehavior.Restrict, keys["FK_rfid_counts_rack"]);
        Assert.Equal(DeleteBehavior.Cascade, keys["FK_rfid_count_lines_count"]);
    }

    // Tarjeta 976: qué tareas dejó o reutilizó cada línea. CASCADE hacia la tarea: la purga borra las tareas antes que los conteos.
    [Fact]
    public void ARfidCountLineKeepsItsTasks()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var task = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(RfidCountLineTask))!;

        Assert.Equal("rfid_count_tasks", task.GetTableName());
        Assert.Equal(
            ["rfid_count_line_id", "task_id"],
            task.FindPrimaryKey()!.Properties.Select(property => property.GetColumnName()));
        var keys = task.GetForeignKeys().ToDictionary(key => key.GetConstraintName()!, key => key.DeleteBehavior);
        Assert.Equal(DeleteBehavior.Cascade, keys["FK_rfid_count_tasks_line"]);
        Assert.Equal(DeleteBehavior.Cascade, keys["FK_rfid_count_tasks_task"]);
        var index = task.GetIndexes().Single(found => found.GetDatabaseName() == "IX_rfid_count_tasks_task");
        Assert.Equal(["task_id"], index.Properties.Select(property => property.GetColumnName()));
    }

    [Fact]
    public void AddRfidCountTasksOnlyAddsItsTable()
    {
        var operations = new AddRfidCountTasks().UpOperations;

        Assert.Equal(2, operations.Count);
        Assert.Equal("rfid_count_tasks", Assert.Single(operations.OfType<CreateTableOperation>()).Name);
        Assert.Equal("rfid_count_tasks", Assert.Single(operations.OfType<CreateIndexOperation>()).Table);
    }

    // Aditiva: un pod viejo no conoce las tablas nuevas y no se borra ni se transforma nada.
    [Fact]
    public void AddRfidCountsOnlyAddsTablesAndIndexes()
    {
        var operations = new AddRfidCounts().UpOperations;

        Assert.All(operations, operation => Assert.True(
            operation is CreateTableOperation or CreateIndexOperation, operation.GetType().Name));
        Assert.Equal(
            ["rfid_count_lines", "rfid_counts"],
            operations.OfType<CreateTableOperation>().Select(table => table.Name).Order());
        Assert.Contains(operations.OfType<CreateIndexOperation>(), index => index.Name == "IX_rfid_tags_tenant_variant");
        // La aprobación busca quién contó por el ajuste de la línea; la mayoría de las líneas no propone ninguno.
        Assert.Equal(
            "adjustment_id IS NOT NULL",
            operations.OfType<CreateIndexOperation>().Single(index => index.Name == "IX_rfid_count_lines_adjustment").Filter);
    }

    [Fact]
    public void TheHandlingLocationIsOnePerWarehouseAndBothNewRolesPassTheCheck()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var model = context.GetService<IDesignTimeModel>().Model;

        var warehouse = model.FindEntityType(typeof(Warehouse))!;
        Assert.Equal("handling_location_id", warehouse.FindProperty(nameof(Warehouse.HandlingLocationId))!.GetColumnName());

        var location = model.FindEntityType(typeof(Location))!;
        var handling = location.GetIndexes().Single(index => index.GetDatabaseName() == WmsDbContext.LocationHandlingIndex);
        Assert.True(handling.IsUnique);
        Assert.Equal("role = 'Handling'", handling.GetFilter());
        Assert.Equal(["warehouse_id"], handling.Properties.Select(property => property.GetColumnName()));

        var roles = location.GetCheckConstraints().Single(check => check.Name == "CK_locations_role").Sql;
        Assert.Contains("'Handling'", roles, StringComparison.Ordinal);
        Assert.Contains("'Packing'", roles, StringComparison.Ordinal);
    }

    // Spec 2026-12-05 (país de la bodega) §4.5: country con default CO en la base (la fila de un pod viejo y las bodegas que ya
    // existen quedan colombianas, D-7), city_name escrito y region_id como referencia blanda, sin FK.
    [Fact]
    public void TheWarehouseLocalityColumnsAreMapped()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var warehouse = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Warehouse))!;

        var country = warehouse.FindProperty(nameof(Warehouse.Country))!;
        Assert.Equal(
            ("country", "character varying(2)", false, (object?)"CO"),
            (country.GetColumnName(), country.GetColumnType(), country.IsNullable, country.GetDefaultValue()));

        var cityName = warehouse.FindProperty(nameof(Warehouse.CityName))!;
        Assert.Equal(("city_name", "character varying(120)", true), (cityName.GetColumnName(), cityName.GetColumnType(), cityName.IsNullable));

        var region = warehouse.FindProperty(nameof(Warehouse.RegionId))!;
        Assert.Equal(("region_id", "uuid", true), (region.GetColumnName(), region.GetColumnType(), region.IsNullable));
        Assert.DoesNotContain(warehouse.GetForeignKeys(), fk => fk.Properties.Contains(region));
    }

    // Spec 2026-12-07 (perfil operativo) §3.2: el perfil va en jsonb, los dos índices únicos garantizan número por bodega y una sola
    // activa, y las tres columnas de manejo del producto nacen en false.
    [Fact]
    public void TheOperatingProfileVersionIsMappedToItsTableWithJsonbAndBothUniqueIndexes()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var model = context.GetService<IDesignTimeModel>().Model;

        var version = model.FindEntityType(typeof(OperatingProfileVersion))!;
        Assert.Equal(("operating_profile_versions", "wms"), (version.GetTableName(), version.GetSchema()));

        var profile = version.FindProperty(nameof(OperatingProfileVersion.Profile))!;
        Assert.Equal(("profile", "jsonb", false), (profile.GetColumnName(), profile.GetColumnType(), profile.IsNullable));
        Assert.Equal("character varying(16)", version.FindProperty(nameof(OperatingProfileVersion.Status))!.GetColumnType());
        Assert.True(version.FindProperty(nameof(OperatingProfileVersion.Version))!.IsConcurrencyToken);

        var number = version.GetIndexes().Single(index => index.GetDatabaseName() == "IX_operating_profile_versions_number");
        Assert.True(number.IsUnique);
        Assert.Equal(["tenant_id", "warehouse_id", "number"], number.Properties.Select(property => property.GetColumnName()));

        var active = version.GetIndexes().Single(index => index.GetDatabaseName() == "IX_operating_profile_versions_active");
        Assert.True(active.IsUnique);
        Assert.Equal("status = 'Active'", active.GetFilter());
        Assert.Equal(["tenant_id", "warehouse_id"], active.Properties.Select(property => property.GetColumnName()));

        var checks = version.GetCheckConstraints().Select(check => check.Name ?? string.Empty).Order(StringComparer.Ordinal).ToArray();
        var fingerprint = version.FindProperty(nameof(OperatingProfileVersion.ProfileFingerprint))!;
        Assert.Equal(
            ("profile_fingerprint", "character varying(10)", true),
            (fingerprint.GetColumnName(), fingerprint.GetColumnType(), fingerprint.IsNullable));
        var engine = version.FindProperty(nameof(OperatingProfileVersion.EngineVersion))!;
        Assert.Equal(
            ("engine_version", "character varying(16)", true), (engine.GetColumnName(), engine.GetColumnType(), engine.IsNullable));
        Assert.Equal(
            [
                "CK_operating_profile_versions_fingerprint",
                "CK_operating_profile_versions_number",
                "CK_operating_profile_versions_profile",
                "CK_operating_profile_versions_stamps",
                "CK_operating_profile_versions_status",
            ],
            checks);

        var variant = model.FindEntityType(typeof(VariantLogisticsProfile))!;
        foreach (var (name, column) in new[]
        {
            (nameof(VariantLogisticsProfile.IsFragile), "is_fragile"),
            (nameof(VariantLogisticsProfile.IsBulky), "is_bulky"),
            (nameof(VariantLogisticsProfile.SpecialHandling), "special_handling"),
        })
        {
            var property = variant.FindProperty(name)!;
            Assert.Equal((column, false, (object?)false), (property.GetColumnName(), property.IsNullable, property.GetDefaultValue()));
        }
    }

    [Fact]
    public void TheProfileJsonRoundTripsInCamelCaseAndToleratesUnknownProperties()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var property = context.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(OperatingProfileVersion))!.FindProperty(nameof(OperatingProfileVersion.Profile))!;
        var converter = property.GetValueConverter()!;
        var zone = Guid.CreateVersion7();
        var settings = new OperatingProfileSettings(
            new OperatingProfileOverrides(1.5m, null, null, null, new ProductClassCounts(1, 2, 3)),
            ["07:00", "15:30"], 10, 20, ["Rack"], "Fefo", [Guid.CreateVersion7()],
            new SortingSettings(zone, 10, 2, 5, "PrintedLabel", ["CountUnits"], 1, 2, 300),
            [new OperatorQualification(Guid.CreateVersion7(), true, null, [zone], [])],
            ["NoGroupPastCutoff"], "SplitAny", [.. OperatingProfileCatalog.Goals]);

        var json = (string)converter.ConvertToProvider(settings)!;

        Assert.Contains("\"cutoffTimes\":[\"07:00\",\"15:30\"]", json, StringComparison.Ordinal);
        Assert.Equal(settings.Goals, ((OperatingProfileSettings)converter.ConvertFromProvider(json)!).Goals);
        Assert.Equal(zone, ((OperatingProfileSettings)converter.ConvertFromProvider(json)!).Sorting!.ZoneLocationId);
        var newer = json.Replace("{\"overrides\"", "{\"somethingNew\":1,\"overrides\"", StringComparison.Ordinal);
        Assert.Equal("Fefo", ((OperatingProfileSettings)converter.ConvertFromProvider(newer)!).Allocation);
    }
}
