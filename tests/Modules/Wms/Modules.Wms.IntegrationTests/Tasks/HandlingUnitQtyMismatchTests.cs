using System.Net;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.HandlingUnitPutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T4b §5.6 (D-4): en un <c>Putaway</c> de placa, <c>short</c> con <c>QtyMismatch</c> y <c>quantityFound = 0</c> desarma la placa en
/// el muelle (suelta y <c>Received</c>, la placa se cierra), deja la novedad con la placa y sin <c>Count</c>, y genera un <c>Putaway</c> suelto por
/// clave. Cualquier otro <c>short</c> sobre la línea de placa es 422.</summary>
public sealed class HandlingUnitQtyMismatchTests
{
    private sealed record Floor(LedgerSetup Setup, Guid V2, Guid Unit, HttpClient Client, TaskDto Task);

    private static async Task<Floor> ArrangeFloorAsync(PostgreSqlContainer database, QepApiFactory factory, bool quarantine = false)
    {
        var s = await ArrangeAsync(database, factory);
        var v2 = await CreateVariantAsync(factory, "V2", null, [1]);
        await CreateStorageBinAsync(s, "S-01", priority: 9);
        PlacaContent[] contents = quarantine
            ? [new PlacaContent(s.VariantId, 6), new PlacaContent(v2, 4, StockStatus.Quarantine)]
            : [new PlacaContent(s.VariantId, 6), new PlacaContent(v2, 4)];
        var unit = await SeedPlacaAtDockAsync(database, factory, s, contents);
        await SeedPlacaPutawayAsync(factory, s, unit);
        var client = await OperatorAsync(factory);
        return new Floor(s, v2, unit, client, await NextAsync(client, s.WarehouseId));
    }

    private static Task<HttpResponseMessage> ShortAsync(Floor floor, decimal found, string type = "QtyMismatch") =>
        ShortRawAsync(floor.Client, floor.Task.Id, floor.Task.Lines[0].Id, ShortBody(floor.Task.LeaseToken!.Value, found, type), Guid.NewGuid().ToString());

    [Fact]
    public async Task BreaksThePlacaAtTheDockAndClosesIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 0);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var dto = await ReadAsync<TaskDto>(response);
        Assert.Equal(("Done", "Short"), (dto.Status, dto.Lines[0].LineStatus));
        Assert.Equal(("Closed", 0m), (await PlacaStatusAsync(database, floor.Unit), await InsidePlacaAsync(database, floor.Unit)));
        var s = floor.Setup;
        Assert.Equal(
            (6m, 4m),
            (await LooseAsync(database, s, s.Receiving, s.VariantId, StockStatus.Received), await LooseAsync(database, s, s.Receiving, floor.V2, StockStatus.Received)));
        // Una sola llamada al ledger, con el motivo Putaway y el documento de la tarea.
        Assert.Equal(1L, await ScalarAsync<long>(
            database, "SELECT count(DISTINCT batch_id) FROM wms.stock_movements WHERE document_type = 'Task' AND reason = 'Putaway'"));
        var incident = Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal("QtyMismatch", incident.Type);
        Assert.Null(incident.VerificationTaskId);
        Assert.Equal(
            (floor.Unit, s.Receiving, "Received", true),
            (await ScalarAsync<Guid>(database, "SELECT handling_unit_id FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<Guid>(database, "SELECT location_id FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<string>(database, "SELECT stock_status FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<bool>(database, "SELECT variant_id IS NULL FROM wms.incidents WHERE id = @id", ("id", incident.Id))));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE type = 'Count'"));
    }

    /// <summary>La respuesta se compone con lo ya persistido: la placa viaja cerrada en el muelle, no como estaba antes del desarme.</summary>
    [Fact]
    public async Task TheResponseCarriesThePlacaClosedAtTheDock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 0);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var placa = Assert.Single((await ReadAsync<TaskDto>(response)).HandlingUnits!);
        Assert.Equal((floor.Unit, floor.Setup.Receiving, "Closed"), (placa.Id, placa.LocationId, placa.Status));
        Assert.Equal(0m, placa.Contents.Sum(content => content.Quantity));
    }

    [Fact]
    public async Task CreatesOneLoosePutawayPerKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 0);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var incident = Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal(
            $"{floor.Setup.VariantId}:6,{floor.V2}:4",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(l.variant_id::text || ':' || trim_scale(l.quantity_planned)::text, ',' ORDER BY l.quantity_planned DESC)
                FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
                WHERE t.type = 'Putaway' AND t.source_type = 'Incident' AND t.source_id = @i AND l.handling_unit_id IS NULL
                  AND l.stock_status = 'Received' AND l.from_location_id = @dock
                """,
                ("i", incident.Id),
                ("dock", floor.Setup.Receiving)));
        Assert.Equal(2L, await ScalarAsync<long>(
            database, "SELECT count(*) FROM wms.tasks WHERE type = 'Putaway' AND source_type = 'Incident' AND source_id = @i", ("i", incident.Id)));
    }

    [Fact]
    public async Task FoundOtherThanZeroIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 0.5m);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.task.invalid_transition"), (response.StatusCode, await CodeOfAsync(response)));
        Assert.Equal(("Active", 0L), (await PlacaStatusAsync(database, floor.Unit), await TaskMovementsAsync(database)));
    }

    [Fact]
    public async Task OtherIncidentTypeIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 0, "ShortMove");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.task.invalid_transition"), (response.StatusCode, await CodeOfAsync(response)));
        Assert.Empty(await IncidentsOfTaskAsync(database, floor.Task.Id));
    }

    [Fact]
    public async Task APlacaWithQuarantineIsNotReady()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory, quarantine: true);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 0);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "wms.task.handling_unit_not_ready"), (response.StatusCode, await CodeOfAsync(response)));
        Assert.Equal(("Active", 0L), (await PlacaStatusAsync(database, floor.Unit), await TaskMovementsAsync(database)));
        Assert.Empty(await IncidentsOfTaskAsync(database, floor.Task.Id));
    }

    [Fact]
    public async Task LooseQtyMismatchThenCountsTheDock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var broken = await ShortAsync(floor, 0);
        Assert.True(broken.IsSuccessStatusCode, await BodyAsync(broken));

        // Uno de los Putaway sueltos: si al llevarlo falta mercancía, el QtyMismatch de línea pide el Count del muelle (T4, DA-18).
        var loose = await NextAsync(floor.Client, floor.Setup.WarehouseId);
        Assert.NotNull(loose.Lines[0].VariantId);
        var response = await ShortRawAsync(
            floor.Client, loose.Id, loose.Lines[0].Id, ShortBody(loose.LeaseToken!.Value, 0, "QtyMismatch"), Guid.NewGuid().ToString());

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var incident = Assert.Single(await IncidentsOfTaskAsync(database, loose.Id));
        var count = await GetAsync(floor.Setup.Manager, Assert.NotNull(incident.VerificationTaskId));
        Assert.Equal(("Count", floor.Setup.Receiving), (count.Type, count.Lines[0].FromLocationId));
    }
}
