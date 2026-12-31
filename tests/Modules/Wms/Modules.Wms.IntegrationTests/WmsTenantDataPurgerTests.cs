using System.Net;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.IntegrationTests.Inbound;
using Modules.Wms.IntegrationTests.Outbound;
using Npgsql;
using Qep.Testing;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Spec 2026-12-10 §2.3 y §2.5 (rebanada 4, tarea 5): el purgador de la bodega deja sin filas lo de la empresa que se elimina, con su
/// ledger, y no toca nada de la otra; sólo abre la excepción del ledger para una empresa con su eliminación pedida, y el ledger vuelve
/// a ser inmutable después.
/// </summary>
public sealed class WmsTenantDataPurgerTests
{
    /// <summary>
    /// Las tablas que la siembra no llena, cada una con su motivo. Se excluyen sólo del «antes &gt; 0», nunca del «0 después». El mínimo
    /// del spec (§6, tarea 5) son las tablas que alguna FK RESTRICT referencia más el ledger, los saldos, las tareas con sus eventos, las
    /// novedades, la entrada, la salida, los ajustes y el equipo; ninguna de estas es referenciada con RESTRICT, así que su orden no
    /// puede romper la purga, y su borrado es el mismo DELETE por tenant_id que el «0 después» sigue comprobando.
    /// </summary>
    private static readonly Dictionary<string, string> NotSeeded = new(StringComparer.Ordinal)
    {
        ["assignment_wakeups"] = "la escribe el motor de asignación automática al despertar a un operario disponible",
        ["balance_checks"] = "la escribe BalanceReconciliationWorker en su corrida periódica",
        ["import_previews"] = "la escribe la vista previa de la importación de saldos iniciales por Excel",
        ["intelligence_ai_requests"] = "la escribe el análisis de bodega con IA, que llama a un proveedor externo",
        ["inventory_event_stops"] = "la escribe el consumidor de inventario sólo cuando detiene un evento que no puede aplicar",
        ["layout_elements"] = "cuelga en cascada del plano de la bodega (warehouse_layouts)",
        ["member_scopes"] = "la escribe la asignación de alcance por bodega de un miembro",
        ["operating_profile_versions"] = "la escribe guardar un perfil operativo",
        ["operator_availability"] = "la escribe la señal de disponibilidad del operario desde el celular",
        ["operator_availability_events"] = "historial de la disponibilidad del operario",
        ["operator_shift_extensions"] = "cuelga en cascada de un turno de operario extendido",
        ["operator_shifts"] = "la escribe abrir el turno de un operario",
        ["relocation_proposals"] = "la escribe proponer reubicaciones desde la inteligencia de bodega",
        ["task_assignment_modes"] = "cuelga en cascada de los ajustes; sólo se escribe al elegir un modo de asignación",
        ["task_dependencies"] = "cuelga en cascada de una tarea con dependencias (reabastecimiento antes del picking)",
        ["warehouse_layouts"] = "la escribe el editor del plano de la bodega",
        ["warehouse_shift_schedules"] = "la escribe el horario de turnos de la bodega",
        ["warehouse_shifts"] = "cuelga en cascada del horario de turnos de la bodega",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Tenant = Guid.Parse(WmsApiHarness.TenantId);

    private static readonly Guid Witness = Guid.Parse(OtherTenantId);

    [Fact]
    public async Task ThePurgeLeavesNoWmsRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var f = await CrossDockFixture.CreateAsync(enabled: false);
        var database = f.Outbound.Database;
        var factory = f.Outbound.Factory;
        await SeedEverythingAsync(f);
        await SeedWitnessAsync(factory, database);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant);
        using var scope = factory.Services.CreateScope();
        var purger = Purger(scope);
        var connectionString = database.GetConnectionString();
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, Witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, Tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(
            before.Where(row => !NotSeeded.ContainsKey(row.Key)),
            row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));
        Assert.True(await MovementsInDefaultAsync(database, Tenant) > 0);

        var purged = await purger.PurgeAsync(Tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, Tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, Witness));
        Assert.Equal(0, await purger.PurgeAsync(Tenant, Ct));
    }

    // Tarjeta gXTzsqKn, caso 2: con lotes de 2 filas (las tablas y el ledger), cada tabla de la empresa se vacía en varias sentencias cortas
    // y la otra empresa conserva todas las suyas.
    [Fact]
    public async Task EveryTableIsPurgedInBatchesSmallerThanItsRows()
    {
        await using var f = await CrossDockFixture.CreateAsync(enabled: false);
        var database = f.Outbound.Database;
        var factory = f.Outbound.Factory;
        await SeedEverythingAsync(f);
        await SeedWitnessAsync(factory, database);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant);
        using var scope = factory.Services.CreateScope();
        var purger = SmallBatchPurger(scope);
        var connectionString = database.GetConnectionString();
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, Witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, Tenant);
        // Sin esto el lote de 2 no se ejercitaría: son tablas con más filas que el lote.
        Assert.All(["locations", "stock_balances", "stock_movements"], table => Assert.True(before[table] > 2, $"{table} has {before[table]} rows"));

        var purged = await purger.PurgeAsync(Tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, Tenant), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, Witness));
    }

    // Tarjeta gXTzsqKn, caso 2: las ubicaciones y las novedades se apuntan a sí mismas (RESTRICT): un lote sólo toma hojas, así que una
    // jerarquía de cuatro niveles se borra sin violar la FK aunque el lote sea de 2.
    [Fact]
    public async Task NestedLocationsAndIncidentsAreDeletedLeavesFirst()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var setup = await WmsLedgerSeeding.ArrangeAsync(database, factory);
        var parent = setup.BinA;
        for (var level = 1; level <= 4; level++)
        {
            var child = Guid.CreateVersion7();
            await ExecuteAsync(
                database,
                """
                INSERT INTO wms.locations (id, tenant_id, warehouse_id, parent_id, code, path, kind, role, is_virtual, allows_storage,
                    allows_picking, max_weight_kg, max_volume_m3, max_units, putaway_priority, storage_classes, status, version, created_at,
                    updated_at)
                SELECT @id, tenant_id, warehouse_id, @parent, code || '-N' || @level, path || '/N' || @level, kind, role, is_virtual,
                    allows_storage, allows_picking, max_weight_kg, max_volume_m3, max_units, putaway_priority, storage_classes, status,
                    version, created_at, updated_at
                FROM wms.locations WHERE id = @template
                """,
                ("id", child),
                ("parent", parent),
                ("level", level),
                ("template", setup.BinA));
            parent = child;
        }

        Guid? previous = null;
        for (var index = 0; index < 3; index++)
        {
            var incident = await Incidents.IncidentTestSupport.NumberAndSaveAsync(
                factory, setup, number => Incidents.IncidentTestSupport.NewIncident(setup, number));
            if (previous is { } father)
            {
                await ExecuteAsync(
                    database, "UPDATE wms.incidents SET parent_incident_id = @parent WHERE id = @id", ("parent", father), ("id", incident.Id));
            }

            previous = incident.Id;
        }

        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant);
        using var scope = factory.Services.CreateScope();

        await SmallBatchPurger(scope).PurgeAsync(Tenant, Ct);

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.locations WHERE tenant_id = @t", ("t", Tenant)));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.incidents WHERE tenant_id = @t", ("t", Tenant)));
    }

    // Host propio: deja DDL en la base.
    // Tarjeta gXTzsqKn, caso 2: cada lote es su propia sentencia confirmada, así que una purga cortada entre lotes (acá, un error de la
    // base en el segundo lote de los saldos) deja lo ya borrado y la siguiente llamada termina sin dejar filas de la empresa.
    [Fact]
    public async Task APurgeCutBetweenBatchesFinishesOnTheNextCall()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var setup = await WmsLedgerSeeding.ArrangeAsync(database, factory);
        foreach (var status in new[] { StockStatus.Available, StockStatus.Received, StockStatus.Quarantine, StockStatus.Blocked, StockStatus.Damaged })
        {
            await WmsLedgerSeeding.SeedBalanceAsync(database, setup, new StockKey(setup.OwnerId, setup.BinA, setup.VariantId, null, status), 1m);
        }

        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant);
        // Cuando quedan 3 saldos (el primer lote de 2 ya salió), la base falla el siguiente borrado.
        await ExecuteAsync(
            database,
            """
            CREATE FUNCTION wms.test_cut_balance_purge() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF (SELECT count(*) FROM wms.stock_balances WHERE tenant_id = OLD.tenant_id) <= 3 THEN
                    RAISE EXCEPTION 'the purge was cut between batches';
                END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER trg_test_cut_balance_purge BEFORE DELETE ON wms.stock_balances
                FOR EACH ROW EXECUTE FUNCTION wms.test_cut_balance_purge();
            """);
        using (var scope = factory.Services.CreateScope())
        {
            await Assert.ThrowsAsync<PostgresException>(() => SmallBatchPurger(scope).PurgeAsync(Tenant, Ct));
        }

        Assert.Equal(3L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_balances WHERE tenant_id = @t", ("t", Tenant)));
        await ExecuteAsync(database, "DROP TRIGGER trg_test_cut_balance_purge ON wms.stock_balances");

        using (var scope = factory.Services.CreateScope())
        {
            await SmallBatchPurger(scope).PurgeAsync(Tenant, Ct);
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_balances WHERE tenant_id = @t", ("t", Tenant)));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouses WHERE tenant_id = @t", ("t", Tenant)));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.owners WHERE tenant_id = @t", ("t", Tenant)));
    }

    // Criterio 2: el ledger mezcla empresas en cada partición; la de la testigo queda entera en las dos.
    [Fact]
    public async Task TheOtherTenantsMovementsStayInEveryPartition()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        await SeedTenantAsync(factory, OtherTenantId);
        var tenant = await SeedMovementAnchorsAsync(factory, database);
        var witness = await SeedMovementAnchorsAsync(factory, database, OtherTenantId);
        await InsertRawMovementAsync(database, tenant, DateTimeOffset.UtcNow);
        await InsertRawMovementAsync(database, tenant, DateTimeOffset.UtcNow.AddYears(5));
        Guid[] witnessMovements =
        [
            await InsertRawMovementAsync(database, witness, DateTimeOffset.UtcNow),
            await InsertRawMovementAsync(database, witness, DateTimeOffset.UtcNow.AddYears(5)),
        ];
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant);
        using var scope = factory.Services.CreateScope();

        await Purger(scope).PurgeAsync(Tenant, Ct);

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE tenant_id = @t", ("t", Tenant)));
        Assert.Equal(witnessMovements.Order(), await MovementIdsAsync(database, "wms.stock_movements", Witness));
        Assert.Equal([witnessMovements[1]], await MovementIdsAsync(database, "wms.stock_movements_default", Witness));
    }

    [Fact]
    public async Task ThePurgeRefusesATenantWithoutADeletionRequest()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var anchors = await SeedMovementAnchorsAsync(factory, database);
        await InsertRawMovementAsync(database, anchors, DateTimeOffset.UtcNow);
        using var scope = factory.Services.CreateScope();
        var purger = Purger(scope);

        await Assert.ThrowsAsync<InvalidOperationException>(() => purger.PurgeAsync(Tenant, Ct));

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE tenant_id = @t", ("t", Tenant)));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouses WHERE tenant_id = @t", ("t", Tenant)));
    }

    // Criterio 3: el ajuste de la purga muere con cada transacción; después, en el mismo scope, el ledger vuelve a rechazar el DELETE.
    [Fact]
    public async Task TheLedgerIsImmutableAgainAfterThePurge()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        await SeedTenantAsync(factory, OtherTenantId);
        await InsertRawMovementAsync(database, await SeedMovementAnchorsAsync(factory, database), DateTimeOffset.UtcNow);
        var witness = await InsertRawMovementAsync(
            database, await SeedMovementAnchorsAsync(factory, database, OtherTenantId), DateTimeOffset.UtcNow);
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, Tenant);
        using var scope = factory.Services.CreateScope();
        await Purger(scope).PurgeAsync(Tenant, Ct);
        var again = await InsertRawMovementAsync(database, await SeedMovementAnchorsAsync(factory, database), DateTimeOffset.UtcNow);
        var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();

        foreach (var id in new[] { again, witness })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() =>
                dbContext.Database.ExecuteSqlAsync($"DELETE FROM wms.stock_movements WHERE id = {id}", Ct));
            Assert.Equal("wms.ledger.immutable", exception.MessageText);
        }

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", again)));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE id = @id", ("id", witness)));
    }

    /// <summary>El purgador real con lotes de 2 filas, para que unas pocas filas den varios lotes (el contenedor usa los de producción).</summary>
    private static WmsTenantDataPurger SmallBatchPurger(IServiceScope scope) =>
        new(
            scope.ServiceProvider.GetRequiredService<WmsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ITenantDeletionState>(),
            tableBatchSize: 2,
            ledgerBatchSize: 2);

    private static ITenantDataPurger Purger(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "wms");

    /// <summary>
    /// La empresa que se elimina, por la API y el harness: bodega con sus ubicaciones, dueño, variantes, lote y serie; stock posteado y
    /// un ajuste contabilizado; un pedido reservado, liberado y asignado (reservas, estado del documento, pedido de salida y su tarea),
    /// la regla de salida; un documento de entrada con su recepción, una placa y conteos, confirmada por menos de lo esperado (novedad
    /// y tarea de almacenamiento); un equipo con su tipo; y movimientos en la partición del mes y en <c>DEFAULT</c>.
    /// </summary>
    private static async Task SeedEverythingAsync(CrossDockFixture f)
    {
        var outbound = f.Outbound;
        var setup = outbound.Setup;
        var manager = outbound.Manager;

        // Stock y ajuste contabilizado: ledger, saldos y la cola de cambios de saldo.
        await outbound.StockAsync(outbound.Bin, 10m);
        await AdjustmentTestSupport.PostedAsync(manager, setup, outbound.Bin, 1m);

        // Lote y serie.
        await WmsLedgerSeeding.CreateLotAsync(outbound.Factory, setup, setup.VariantId, "L-0001");
        var serialVariant = await CreateVariantAsync(outbound.Factory, "SER-1", null, [1], "Producto con serie");
        await WmsLedgerSeeding.SetTrackingAsync(manager, serialVariant, "Serial");
        await WmsLedgerSeeding.ReceiveSerialAsync(outbound.Factory, setup, "SN-0001", outbound.Bin, variant: serialVariant);

        // Salida: regla, pedido reservado, liberado y asignado.
        await outbound.SetRuleAsync("Store", "Manual", "Supervisor");
        var order = await outbound.ReservedOrderAsync([outbound.Line(2m)]);
        var released = await outbound.ReleaseAsync(order.Id);
        await outbound.AllocateAsync(released.Id, released.Version);

        // Entrada: documento por 10, recepción con una placa y conteos por 8; al confirmar, la novedad por lo que faltó.
        var receiving = f.Receiving;
        var document = await receiving.OpenDocumentAsync(receiving.ConfirmedOrder(ReceivingFixture.Line(setup.VariantId, 10m)).Id);
        var receipt = await receiving.StartReceiptAsync(document.Id);
        var unit = await receiving.OpenUnitAsync(receipt.Id);
        await receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(setup.VariantId, 5m, handlingUnitId: unit.Id));
        await receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(setup.VariantId, 3m));
        var counted = await receiving.GetReceiptAsync(receipt.Id);
        await receiving.ConfirmAsync(receipt.Id, counted.Version);

        // Una novedad con su evento, por los puertos del handler (las pruebas de novedades siembran así).
        await Incidents.IncidentTestSupport.NumberAndSaveAsync(
            outbound.Factory, setup, number => Incidents.IncidentTestSupport.NewIncident(setup, number));

        // Equipo con su tipo. Listar los tipos siembra el catálogo de fábrica de la empresa.
        await EquipmentTestSupport.ListTypesAsync(manager);
        var type = await EquipmentTestSupport.CreateTypeAsync(manager, "Zorra hidráulica");
        await EquipmentTestSupport.CreateEquipmentAsync(manager, outbound.WarehouseId, "CAR-01", type.GetProperty("id").GetGuid());

        // Un movimiento en la partición DEFAULT: la API valida la ventana de occurredAt, así que va crudo.
        await InsertRawMovementAsync(
            outbound.Database,
            new MovementAnchors(setup.OwnerId, setup.BinA, setup.Receiving, setup.WarehouseId),
            DateTimeOffset.UtcNow.AddYears(5));

        await InsertRfidTagAsync(outbound.Database, Tenant);
        await RfidCountTestSupport.InsertCountAsync(outbound.Database, Tenant, setup.WarehouseId, setup.BinA, Guid.CreateVersion7());
        // Tarjeta 976: el conteo apunta a una tarea, y la purga borra las tareas antes que los conteos.
        await ExecuteAsync(
            outbound.Database,
            """
            INSERT INTO wms.rfid_count_tasks (rfid_count_line_id, task_id)
            SELECT l.id, (SELECT id FROM wms.tasks WHERE tenant_id = @t ORDER BY id LIMIT 1)
            FROM wms.rfid_count_lines l JOIN wms.rfid_counts c ON c.id = l.rfid_count_id
            WHERE c.tenant_id = @t
            """,
            ("t", Tenant));
    }

    // El mismo EPC en las dos empresas: la purga de una no puede llevarse el de la otra.
    private static Task<int> InsertRfidTagAsync(TestDatabase database, Guid tenantId) =>
        ExecuteAsync(
            database,
            """
            INSERT INTO wms.rfid_tags (id, tenant_id, epc, variant_id, assigned_by, assigned_at)
            VALUES (@id, @t, 'E28011700000021902C74370', @variant, @member, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("t", tenantId),
            ("variant", Guid.CreateVersion7()),
            ("member", Guid.CreateVersion7()));

    /// <summary>La testigo: su bodega, sus ubicaciones y su dueño, movimientos en las dos particiones y un equipo con su tipo.</summary>
    private static async Task SeedWitnessAsync(QepApiFactory factory, TestDatabase database)
    {
        await SeedTenantAsync(factory, OtherTenantId);
        var anchors = await SeedMovementAnchorsAsync(factory, database, OtherTenantId);
        await InsertRawMovementAsync(database, anchors, DateTimeOffset.UtcNow);
        await InsertRawMovementAsync(database, anchors, DateTimeOffset.UtcNow.AddYears(5));
        using var manager = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        await EquipmentTestSupport.ListTypesAsync(manager, OtherTenantId);
        var type = await EquipmentTestSupport.JsonAsync(
            await manager.SendAsync(
                EquipmentTestSupport.Write(HttpMethod.Post, EquipmentTestSupport.TypesUrl(OtherTenantId), new { name = "Zorra hidráulica" }), Ct),
            HttpStatusCode.Created);
        await EquipmentTestSupport.JsonAsync(
            await manager.SendAsync(
                EquipmentTestSupport.Write(
                    HttpMethod.Post,
                    EquipmentTestSupport.EquipmentUrl(anchors.WarehouseId, OtherTenantId),
                    EquipmentTestSupport.EquipmentBody("CAR-01", type.GetProperty("id").GetGuid())),
                Ct),
            HttpStatusCode.Created);
        await InsertRfidTagAsync(database, Witness);
        await RfidCountTestSupport.InsertCountAsync(database, Witness, anchors.WarehouseId, anchors.FromLocationId, Guid.CreateVersion7());
    }

    private static Task<long> MovementsInDefaultAsync(TestDatabase database, Guid tenantId) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements_default WHERE tenant_id = @t", ("t", tenantId));

    private static async Task<List<Guid>> MovementIdsAsync(TestDatabase database, string table, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT id FROM {table} WHERE tenant_id = @t ORDER BY id", connection);
        command.Parameters.AddWithValue("t", tenantId);
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
