using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>La migración <c>AddInboundReceiving</c> (spec T3a §5 y §12): las tablas del documento de entrada, la recepción y sus conteos,
/// el relleno del muelle de las bodegas anteriores, los CHECK de novedades ampliados, y los repositorios sobre ese esquema.</summary>
public sealed class InboundReceivingMigrationTests
{
    private const string InsertDocument = """
        INSERT INTO wms.inbound_documents
            (id, tenant_id, owner_id, warehouse_id, source_type, source_id, source_number, supplier_name, status, opened_by, opened_at, version)
        VALUES (@id, @tenant, @owner, @warehouse, 'PurchaseOrder', @source, 'OC-0001', 'Proveedor SA', @status, @by, now(), 1)
        """;

    private const string InsertReceipt = """
        INSERT INTO wms.receipts (id, tenant_id, inbound_document_id, status, started_by, started_at, version)
        VALUES (@id, @tenant, @document, @status, @by, now(), 1)
        """;

    private const string InsertCount = """
        INSERT INTO wms.receipt_counts
            (id, tenant_id, receipt_id, variant_id, condition, lot_unknown, delta, photo_file_ids, counted_by, counted_at, operation_key)
        VALUES (@id, @tenant, @receipt, @variant, 'Good', false, 1, '[]'::jsonb, @by, now(), @key)
        """;

    private const string InsertIncident = """
        INSERT INTO wms.incidents
            (id, tenant_id, warehouse_id, owner_id, number, type, status, resolution, resolved_at, reported_by, reported_at, version,
             inbound_document_id, receipt_id, inbound_source_line_id)
        VALUES (@id, @tenant, @warehouse, @owner, @number, @type, @status, @resolution, @resolvedAt, @by, now(), 1, @document, @receipt, @line)
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WmsDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<WmsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
            .Options);

    // Baja Wms a la migración anterior a la de recepción, deja que `arrange` toque las bodegas y vuelve a subir: el host ya migró todo
    // a la última. Sube sólo hasta antes de DeleteExistingWarehouses, que borraría las bodegas sembradas (WmsMigrationRewind).
    private static async Task RewindAndMigrateAsync(string connectionString, Func<Task> arrange)
    {
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(
            context.Database.GetMigrations().Single(id => id.EndsWith("_AddWarehouseReceivingLocationIds", StringComparison.Ordinal)), Ct);
        await arrange();
        await migrator.MigrateAsync(WmsMigrationRewind.LastBeforeWarehouseReset(context), Ct);
    }

    private static Task<Guid> DockOfAsync(PostgreSqlContainer database, Guid warehouseId) =>
        ScalarAsync<Guid>(
            database,
            "SELECT id FROM wms.locations WHERE warehouse_id = @w AND role = 'Receiving' AND kind = 'Dock'",
            ("w", warehouseId));

    [Fact]
    public async Task TheMigrationBackfillsTheReceivingDockOfOldWarehouses()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var dock = await DockOfAsync(database, warehouse.Id);

        await RewindAndMigrateAsync(
            database.GetConnectionString(),
            () => ExecuteAsync(database, "UPDATE wms.warehouses SET receiving_dock_id = NULL WHERE id = @w", ("w", warehouse.Id)));

        Assert.Equal(dock, await ScalarAsync<Guid>(database, "SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w", ("w", warehouse.Id)));
    }

    [Fact]
    public async Task AWarehouseWithoutAReceivingDockStaysNull()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        await RewindAndMigrateAsync(
            database.GetConnectionString(),
            async () =>
            {
                await ExecuteAsync(database, "UPDATE wms.warehouses SET receiving_dock_id = NULL WHERE id = @w", ("w", warehouse.Id));
                await ExecuteAsync(
                    database,
                    "UPDATE wms.locations SET role = 'Storage' WHERE warehouse_id = @w AND role = 'Receiving' AND kind = 'Dock'",
                    ("w", warehouse.Id));
            });

        Assert.Null(await ScalarAsync<Guid?>(database, "SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w", ("w", warehouse.Id)));
    }

    [Fact]
    public async Task TheBackfillKeepsADockThatWasAlreadySet()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var current = await ScalarAsync<Guid?>(database, "SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w", ("w", warehouse.Id));
        var other = Guid.CreateVersion7();

        await RewindAndMigrateAsync(
            database.GetConnectionString(),
            () => ExecuteAsync(database, "UPDATE wms.warehouses SET receiving_dock_id = @d WHERE id = @w", ("d", other), ("w", warehouse.Id)));

        Assert.NotEqual(current, other);
        Assert.Equal(other, await ScalarAsync<Guid>(database, "SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w", ("w", warehouse.Id)));
    }

    [Fact]
    public async Task TheBackfillPrefersARealDockOverAVirtualOneAndASecondDockKeepsTheLowestId()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var dock = await DockOfAsync(database, warehouse.Id);

        await RewindAndMigrateAsync(
            database.GetConnectionString(),
            async () =>
            {
                await ExecuteAsync(database, "UPDATE wms.warehouses SET receiving_dock_id = NULL WHERE id = @w", ("w", warehouse.Id));
                // REC-01 renombrado: ya no gana por código. Un muelle virtual con un id menor y uno real más nuevo no la desplazan.
                await ExecuteAsync(database, "UPDATE wms.locations SET code = 'REC-X' WHERE id = @d", ("d", dock));
                await CopyDockAsync(database, dock, Guid.Parse("00000000-0000-7000-8000-000000000001"), "REC-V", isVirtual: true);
                await CopyDockAsync(database, dock, Guid.CreateVersion7(), "REC-02", isVirtual: false);
            });

        Assert.Equal(dock, await ScalarAsync<Guid>(database, "SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w", ("w", warehouse.Id)));
    }

    private static Task<int> CopyDockAsync(PostgreSqlContainer database, Guid source, Guid id, string code, bool isVirtual) =>
        ExecuteAsync(
            database,
            """
            CREATE TEMP TABLE dock_copy AS SELECT * FROM wms.locations WHERE id = @source;
            UPDATE dock_copy SET id = @id, code = @code, path = path || @code, is_virtual = @virtual, allows_storage = allows_storage AND NOT @virtual, allows_picking = allows_picking AND NOT @virtual;
            INSERT INTO wms.locations SELECT * FROM dock_copy;
            DROP TABLE dock_copy;
            """,
            ("source", source),
            ("id", id),
            ("code", code),
            ("virtual", isVirtual));

    [Fact]
    public async Task AnInboundDocumentNeedsARealWarehouseAndOwner()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        async Task<PostgresException> InsertAsync(Guid owner, Guid warehouse) =>
            await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
                database,
                InsertDocument,
                ("id", Guid.CreateVersion7()),
                ("tenant", Guid.Parse(WmsApiHarness.TenantId)),
                ("owner", owner),
                ("warehouse", warehouse),
                ("source", Guid.CreateVersion7()),
                ("status", "Open"),
                ("by", Guid.CreateVersion7())));

        var error = await InsertAsync(Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.Equal("23503", error.SqlState);
        Assert.Contains("FK_inbound_documents_", error.ConstraintName);

        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "FKW");
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.owners (id, tenant_id, kind, name, is_active, version, created_at, updated_at)
            VALUES (@id, @tenant, 'Client', 'Dueño', true, 1, now(), now())
            """,
            ("id", Guid.Parse("00000000-0000-7000-8000-0000000000aa")),
            ("tenant", Guid.Parse(WmsApiHarness.TenantId)));
        Assert.Equal("FK_inbound_documents_warehouse", (await InsertAsync(Guid.Parse("00000000-0000-7000-8000-0000000000aa"), Guid.CreateVersion7())).ConstraintName);
        Assert.Equal("FK_inbound_documents_owner", (await InsertAsync(Guid.CreateVersion7(), warehouse.Id)).ConstraintName);
    }

    [Fact]
    public async Task OnlyOneOpenDocumentPerPurchaseOrderEvenInAnotherWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var other = await CreateWarehouseAsync(s.Manager, "MED");
        var source = Guid.CreateVersion7();

        await InsertDocumentAsync(database, s, s.WarehouseId, source, "Open");
        var violation = await Assert.ThrowsAsync<PostgresException>(() => InsertDocumentAsync(database, s, other.Id, source, "Open"));

        Assert.Equal((PostgresErrorCodes.UniqueViolation, "IX_inbound_documents_open_source"), (violation.SqlState, violation.ConstraintName));
        // Un cerrado más un abierto no choca: el índice es parcial.
        await InsertDocumentAsync(database, s, other.Id, source, "Closed");
        await InsertDocumentAsync(database, s, other.Id, Guid.CreateVersion7(), "Open");
    }

    [Fact]
    public async Task OnlyOneCountingReceiptPerDocument()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var document = await InsertDocumentAsync(database, s, s.WarehouseId, Guid.CreateVersion7(), "Open");

        await InsertReceiptAsync(database, s, document, "Counting");
        var violation = await Assert.ThrowsAsync<PostgresException>(() => InsertReceiptAsync(database, s, document, "Counting"));

        Assert.Equal((PostgresErrorCodes.UniqueViolation, "IX_receipts_counting"), (violation.SqlState, violation.ConstraintName));
        await InsertReceiptAsync(database, s, document, "Confirmed");
        await InsertReceiptAsync(database, s, document, "Discarded");
    }

    [Fact]
    public async Task ACountOperationKeyIsUniquePerTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var document = await InsertDocumentAsync(database, s, s.WarehouseId, Guid.CreateVersion7(), "Open");
        var receipt = await InsertReceiptAsync(database, s, document, "Counting");
        var otherTenant = Guid.Parse(OtherTenantId);

        await InsertCountAsync(database, s.TenantId, receipt, s.VariantId, "key-1");
        var violation = await Assert.ThrowsAsync<PostgresException>(() => InsertCountAsync(database, s.TenantId, receipt, s.VariantId, "key-1"));

        Assert.Equal((PostgresErrorCodes.UniqueViolation, "IX_receipt_counts_operation_key"), (violation.SqlState, violation.ConstraintName));
        await InsertCountAsync(database, otherTenant, receipt, s.VariantId, "key-1");
    }

    [Fact]
    public async Task AZeroDeltaCountIsRejectedByTheDatabase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var document = await InsertDocumentAsync(database, s, s.WarehouseId, Guid.CreateVersion7(), "Open");
        var receipt = await InsertReceiptAsync(database, s, document, "Counting");

        var violation = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            database,
            InsertCount.Replace("'Good', false, 1,", "'Good', false, 0,", StringComparison.Ordinal),
            ("id", Guid.CreateVersion7()),
            ("tenant", s.TenantId),
            ("receipt", receipt),
            ("variant", s.VariantId),
            ("by", Guid.NewGuid()),
            ("key", "zero")));

        Assert.Equal((PostgresErrorCodes.CheckViolation, "CK_receipt_counts_delta"), (violation.SqlState, violation.ConstraintName));
    }

    [Fact]
    public async Task TheIncidentChecksAdmitTheReceivingTypesAndResolutions()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var document = await InsertDocumentAsync(database, s, s.WarehouseId, Guid.CreateVersion7(), "Open");

        foreach (var (type, resolution) in new[]
        {
            ("OverReceipt", "ReturnToSupplier"), ("UnexpectedItem", "AcceptIntoStock"), ("DamagedOnReceipt", "WriteOff"),
            ("ShortReceipt", "Accept"), ("LotMissing", "CompleteLot"), ("LateCount", "AcceptIntoStock"),
        })
        {
            await InsertIncidentAsync(database, s, document, type, "Resolved", resolution);
        }

        var badType = await Assert.ThrowsAsync<PostgresException>(() => InsertIncidentAsync(database, s, document, "Bogus", "Open", null));
        var badResolution = await Assert.ThrowsAsync<PostgresException>(() => InsertIncidentAsync(database, s, document, "OverReceipt", "Resolved", "Bogus"));

        Assert.Equal((PostgresErrorCodes.CheckViolation, "CK_incidents_type"), (badType.SqlState, badType.ConstraintName));
        Assert.Equal((PostgresErrorCodes.CheckViolation, "CK_incidents_resolution"), (badResolution.SqlState, badResolution.ConstraintName));
        Assert.Equal(1L, await ScalarAsync<long>(
            database, "SELECT count(*) FROM wms.incidents WHERE type = 'LotMissing' AND inbound_document_id = @d AND receipt_id IS NOT NULL AND inbound_source_line_id IS NOT NULL", ("d", document)));
    }

    [Fact]
    public async Task ASettingsRowRoundTripsThroughTheRepository()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<IWmsSettingsRepository>();
            Assert.Null(await settings.FindAsync(Guid.Parse(TenantId), Ct));
        }

        await ExecuteAsync(
            database,
            "INSERT INTO wms.settings (tenant_id, receiving_enabled, version, updated_at) VALUES (@t, true, 3, now())",
            ("t", Guid.Parse(TenantId)));

        await using var reading = factory.Services.CreateAsyncScope();
        var found = await reading.ServiceProvider.GetRequiredService<IWmsSettingsRepository>().FindAsync(Guid.Parse(TenantId), Ct);

        Assert.NotNull(found);
        Assert.True(found.ReceivingEnabled);
        Assert.Equal(3L, found.Version);
        Assert.Null(await reading.ServiceProvider.GetRequiredService<IWmsSettingsRepository>().FindAsync(Guid.Parse(OtherTenantId), Ct));
    }

    [Fact]
    public async Task TheRepositoryRoundTripsADocumentWithLinesAReceiptAndItsCounts()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var member = Guid.CreateVersion7();
        var line1 = Guid.CreateVersion7();
        var line2 = Guid.CreateVersion7();
        var photo = Guid.CreateVersion7();
        var source = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var document = InboundDocument.Open(
            s.TenantId, s.OwnerId, s.WarehouseId, InboundSourceTypes.PurchaseOrder, source, "OC-0009", "Proveedor SA",
            [
                new InboundLineSnapshot(line1, s.VariantId, "V1", "Producto", 10m),
                new InboundLineSnapshot(line2, null, "X", "Sin variante", 4m),
            ],
            member, now);
        var receipt = Receipt.Start(s.TenantId, document.Id, member, now);
        var good = ReceiptCount.Record(
            s.TenantId, receipt.Id,
            new ReceiptCountInput(s.VariantId, line1, 6m, "L-1", new DateOnly(2027, 5, 1), ReceiptCondition.Good, false, [], "7701", "zebra", now),
            member, "k-good");
        var damaged = ReceiptCount.Record(
            s.TenantId, receipt.Id,
            new ReceiptCountInput(s.VariantId, line1, 2m, null, null, ReceiptCondition.Damaged, false, [photo], null, null, now),
            member, "k-damaged");
        var unknownLot = ReceiptCount.Record(
            s.TenantId, receipt.Id,
            new ReceiptCountInput(s.VariantId, null, 1m, null, null, ReceiptCondition.Good, true, [], null, null, now),
            member, "k-lot");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var documents = scope.ServiceProvider.GetRequiredService<IInboundDocumentRepository>();
            var receipts = scope.ServiceProvider.GetRequiredService<IReceiptRepository>();
            documents.Add(document);
            receipts.Add(receipt);
            receipts.AddCount(good);
            receipts.AddCount(damaged);
            receipts.AddCount(unknownLot);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var documents = scope.ServiceProvider.GetRequiredService<IInboundDocumentRepository>();
            var receipts = scope.ServiceProvider.GetRequiredService<IReceiptRepository>();
            var tenant = s.TenantId;

            var loaded = await documents.GetAsync(tenant, document.Id, Ct);
            Assert.NotNull(loaded);
            Assert.Equal((s.WarehouseId, s.OwnerId, "OC-0009", "Proveedor SA", InboundDocumentStatus.Open), (loaded.WarehouseId, loaded.OwnerId, loaded.SourceNumber, loaded.SupplierName, loaded.Status));
            Assert.Equal([line1, line2], loaded.Lines.OrderBy(l => l.Position).Select(l => l.SourceLineId));
            Assert.Equal(new Guid?[] { s.VariantId, null }, loaded.Lines.OrderBy(l => l.Position).Select(l => l.VariantId));
            Assert.Null(await documents.GetAsync(Guid.Parse(OtherTenantId), document.Id, Ct));

            Assert.Equal(document.Id, (await documents.FindOpenBySourceAsync(tenant, InboundSourceTypes.PurchaseOrder, source, Ct))!.Id);
            Assert.False(await documents.HasClosedForSourceAsync(tenant, InboundSourceTypes.PurchaseOrder, source, Ct));
            Assert.Equal(document.Id, (await documents.FindOpenIdsBySourceAsync(tenant, [source, Guid.NewGuid()], Ct))[source]);
            Assert.Empty(await documents.FindClosedSourcesAsync(tenant, [source], Ct));
            var (items, total) = await documents.ListAsync(tenant, InboundDocumentStatus.Open, s.WarehouseId, 1, 10, Ct);
            Assert.Equal((1, document.Id), (total, Assert.Single(items).Id));
            Assert.Equal(0, (await documents.ListAsync(tenant, InboundDocumentStatus.Closed, null, 1, 10, Ct)).Total);
            // Sólo la línea con variante cuenta para la variante; el total por bodega suma las dos líneas (10 + 4).
            Assert.Equal(10m, await documents.SumExpectedAsync(tenant, s.WarehouseId, s.OwnerId, s.VariantId, Ct));
            Assert.Equal(14m, await documents.SumExpectedAsync(tenant, s.WarehouseId, null, null, Ct));
            Assert.Equal(0m, await documents.SumExpectedAsync(tenant, Guid.NewGuid(), null, null, Ct));

            await using var transaction = await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().BeginTransactionAsync(Ct);
            Assert.True(await receipts.LockAsync(tenant, receipt.Id, Ct));
            Assert.False(await receipts.LockAsync(tenant, Guid.NewGuid(), Ct));
            var counting = await receipts.FindCountingAsync(tenant, document.Id, Ct);
            Assert.Equal(receipt.Id, counting!.Id);
            Assert.Equal(receipt.Id, (await receipts.GetAsync(tenant, receipt.Id, Ct))!.Id);
            Assert.Equal(receipt.Id, Assert.Single(await receipts.ListByDocumentAsync(tenant, document.Id, Ct)).Id);

            var counts = await receipts.ListCountsAsync(tenant, receipt.Id, Ct);
            // Ordenados por id; UUID v7 de un mismo milisegundo no crece solo, así que se compara el conjunto y el orden por id.
            Assert.Equal(new[] { good.Id, damaged.Id, unknownLot.Id }.Order(), counts.Select(c => c.Id));
            var storedDamaged = counts.Single(c => c.Id == damaged.Id);
            Assert.Equal([photo], storedDamaged.PhotoFileIds);
            Assert.Equal((ReceiptCondition.Damaged, 2m, "k-damaged"), (storedDamaged.Condition, storedDamaged.Delta, storedDamaged.OperationKey));
            var storedGood = counts.Single(c => c.Id == good.Id);
            Assert.Equal(("L-1", new DateOnly(2027, 5, 1), "7701", "zebra"), (storedGood.LotCode, storedGood.ExpiresOn, storedGood.RawCode, storedGood.DeviceId));
            Assert.True(counts.Single(c => c.Id == unknownLot.Id).LotUnknown);

            // «Contado en curso» por línea de la orden: lo bueno y lo dañado de la línea 1; lo sin línea no aparece.
            var byLine = await receipts.SumCountingByLineAsync(tenant, document.Id, Ct);
            Assert.Equal(8m, byLine[line1]);
            Assert.DoesNotContain(line2, byLine.Keys);
        }
    }

    private static async Task<Guid> InsertDocumentAsync(PostgreSqlContainer database, LedgerSetup s, Guid warehouse, Guid source, string status)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            InsertDocument,
            ("id", id),
            ("tenant", s.TenantId),
            ("owner", s.OwnerId),
            ("warehouse", warehouse),
            ("source", source),
            ("status", status),
            ("by", Guid.NewGuid()));
        return id;
    }

    private static async Task<Guid> InsertReceiptAsync(PostgreSqlContainer database, LedgerSetup s, Guid document, string status)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            InsertReceipt,
            ("id", id),
            ("tenant", s.TenantId),
            ("document", document),
            ("status", status),
            ("by", Guid.NewGuid()));
        return id;
    }

    private static Task<int> InsertCountAsync(PostgreSqlContainer database, Guid tenant, Guid receipt, Guid variant, string key) =>
        ExecuteAsync(
            database,
            InsertCount,
            ("id", Guid.CreateVersion7()),
            ("tenant", tenant),
            ("receipt", receipt),
            ("variant", variant),
            ("by", Guid.NewGuid()),
            ("key", key));

    private static Task<int> InsertIncidentAsync(
        PostgreSqlContainer database, LedgerSetup s, Guid document, string type, string status, string? resolution) =>
        ExecuteAsync(
            database,
            InsertIncident,
            ("id", Guid.CreateVersion7()),
            ("tenant", s.TenantId),
            ("warehouse", s.WarehouseId),
            ("owner", s.OwnerId),
            ("number", $"NOV-{Guid.NewGuid():N}"[..28]),
            ("type", type),
            ("status", status),
            ("resolution", resolution),
            ("resolvedAt", resolution is null ? null : DateTimeOffset.UtcNow),
            ("by", Guid.NewGuid()),
            ("document", document),
            ("receipt", Guid.CreateVersion7()),
            ("line", Guid.CreateVersion7()));
}
