using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.HandlingUnitPutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T4b §5.3 y §5.4 (D-1 opción C): reclamar un <c>Putaway</c> de placa sugiere bins para la placa entera y confirmarlo lleva todo
/// su contenido al bin en un solo lote, <c>Available</c> y suelto; la placa queda <c>Closed</c> en el bin.</summary>
public sealed class HandlingUnitPutawayConfirmTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Floor(LedgerSetup Setup, Guid Second, Guid Unit, HttpClient Client, TaskDto Task);

    // Una placa con 6 de V1 en el muelle, dos bins (S-01 con prioridad 9 y S-02 con 8) y la tarea ya reclamada.
    private static async Task<Floor> ArrangeFloorAsync(
        Testcontainers.PostgreSql.PostgreSqlContainer database, QepApiFactory factory, params PlacaContent[] contents)
    {
        var s = await ArrangeAsync(database, factory);
        await CreateStorageBinAsync(s, "S-01", priority: 9);
        var second = await CreateStorageBinAsync(s, "S-02", priority: 8);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, contents.Length == 0 ? [new PlacaContent(s.VariantId, 6)] : contents);
        await SeedPlacaPutawayAsync(factory, s, unit);
        var client = await OperatorAsync(factory);
        return new Floor(s, second, unit, client, await NextAsync(client, s.WarehouseId));
    }

    [Fact]
    public async Task ClaimSuggestsBinsForTheWholePlaca()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var v2 = await CreateVariantAsync(factory, "V2", null, [1]);
        // S-01 tiene la mejor prioridad pero no le caben las 10 de la placa; S-03 ya tiene V2 disponible: consolida.
        var small = await CreateStorageBinAsync(s, "S-01", priority: 9, maxUnits: 5);
        var second = await CreateStorageBinAsync(s, "S-02", priority: 8);
        var holds = await CreateStorageBinAsync(s, "S-03");
        await StockAsync(factory, s, holds, 1, variant: v2);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6), new PlacaContent(v2, 4));
        await SeedPlacaPutawayAsync(factory, s, unit);
        using var client = await OperatorAsync(factory);

        var task = await NextAsync(client, s.WarehouseId);

        var line = Assert.Single(task.Lines);
        Assert.Equal(((Guid?)null, (Guid?)unit, 1m, "Received"),(line.VariantId, line.HandlingUnitId, line.QuantityPlanned, line.StockStatus));
        Assert.Equal(
            [(holds, "HoldsSameProduct"), (second, "Default"), (s.BinA, "Default")],
            line.SuggestedLocations.Select(value => (value.LocationId, value.Reason)).ToArray());
        Assert.DoesNotContain(line.SuggestedLocations, value => value.LocationId == small);
        Assert.Equal(holds, line.ToLocationId);
        // La placa viaja con su contenido: la pantalla muestra qué lleva antes de pedir el bin.
        var placa = Assert.Single(task.HandlingUnits!);
        Assert.Equal(unit, placa.Id);
        Assert.Equal(10m, placa.Contents.Sum(content => content.Quantity));
    }

    [Fact]
    public async Task ConfirmMovesEveryKeyInOneBatch()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s0 = await ArrangeAsync(database, factory);
        var v2 = await CreateVariantAsync(factory, "V2", null, [1]);
        await CreateStorageBinAsync(s0, "S-01", priority: 9);
        var unit = await SeedPlacaAtDockAsync(database, factory, s0, new PlacaContent(s0.VariantId, 6), new PlacaContent(v2, 4));
        await SeedPlacaPutawayAsync(factory, s0, unit);
        using var client = await OperatorAsync(factory);
        var task = await NextAsync(client, s0.WarehouseId);

        var response = await ConfirmRawAsync(client, task, ConfirmBody(task, 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Done", (await ReadAsync<TaskDto>(response)).Status);
        Assert.Equal(2L, await TaskMovementsAsync(database));
        Assert.Equal(
            1L, await ScalarAsync<long>(database, "SELECT count(DISTINCT batch_id) FROM wms.stock_movements WHERE document_type = 'Task'"));
        Assert.Equal(
            ("Putaway", "Received", "Available"),
            (await ScalarAsync<string>(database, "SELECT DISTINCT reason FROM wms.stock_movements WHERE document_type = 'Task'"),
                await ScalarAsync<string>(database, "SELECT DISTINCT from_status FROM wms.stock_movements WHERE document_type = 'Task'"),
                await ScalarAsync<string>(database, "SELECT DISTINCT to_status FROM wms.stock_movements WHERE document_type = 'Task'")));
    }

    [Fact]
    public async Task ContentLandsAvailable()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var bin = floor.Task.Lines[0].ToLocationId!.Value;

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var s = floor.Setup;
        // Suelto y disponible en el bin; nada queda Received en el muelle ni dentro de la placa.
        Assert.Equal(6m, await LooseAsync(database, s, bin, s.VariantId, StockStatus.Available));
        Assert.Equal(0m, await OnHandAtAsync(database, s.Receiving, s.VariantId, StockStatus.Received));
        Assert.Equal(0m, await InsidePlacaAsync(database, floor.Unit));
    }

    [Fact]
    public async Task PlacaEndsClosedAtTheBin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var bin = floor.Task.Lines[0].ToLocationId!.Value;

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Closed", await PlacaStatusAsync(database, floor.Unit));
        Assert.Equal(bin, await PlacaLocationAsync(database, floor.Unit));
    }

    /// <summary>La respuesta se compone con lo ya persistido: la placa viaja en el bin y cerrada, no como estaba en el muelle.</summary>
    [Fact]
    public async Task TheResponseCarriesThePlacaAtTheBin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var bin = floor.Task.Lines[0].ToLocationId!.Value;

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var placa = Assert.Single((await ReadAsync<TaskDto>(response)).HandlingUnits!);
        Assert.Equal((floor.Unit, bin, "Closed"), (placa.Id, placa.LocationId, placa.Status));
        Assert.Equal(0m, placa.Contents.Sum(content => content.Quantity));
    }

    [Fact]
    public async Task MixedPlacaMovesAllVariantsAndLots()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var v2 = await CreateVariantAsync(factory, "V2", null, [1]);
        await SetTrackingAsync(s.Manager, s.VariantId, "Lot");
        var first = await CreateLotAsync(factory, s, s.VariantId, "L-1");
        var second = await CreateLotAsync(factory, s, s.VariantId, "L-2");
        var bin = await CreateStorageBinAsync(s, "S-01", priority: 9);
        var unit = await SeedPlacaAtDockAsync(
            database,
            factory,
            s,
            new PlacaContent(s.VariantId, 3, LotId: first),
            new PlacaContent(s.VariantId, 2, LotId: second),
            new PlacaContent(v2, 4));
        await SeedPlacaPutawayAsync(factory, s, unit);
        using var client = await OperatorAsync(factory);
        var task = await NextAsync(client, s.WarehouseId);

        var response = await ConfirmRawAsync(client, task, ConfirmBody(task, 1, to: bin));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3m, await LooseAsync(database, s, bin, s.VariantId, StockStatus.Available, first));
        Assert.Equal(2m, await LooseAsync(database, s, bin, s.VariantId, StockStatus.Available, second));
        Assert.Equal(4m, await LooseAsync(database, s, bin, v2, StockStatus.Available));
        Assert.Equal(3L, await TaskMovementsAsync(database));
    }

    [Fact]
    public async Task AnotherBinNeedsTheReason()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var other = await CreateStorageBinAsync(floor.Setup, "S-09");
        // S-09 no está entre las sugeridas (S-01, S-02 y el bin de la siembra).
        Assert.DoesNotContain(floor.Task.Lines[0].SuggestedLocations, value => value.LocationId == other);

        var without = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 1, to: other));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, without.StatusCode);
        Assert.Equal("wms.task.location_mismatch", await CodeOfAsync(without));
        Assert.Equal(0L, await TaskMovementsAsync(database));

        var with = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 1, to: other, overrideReason: "Pasillo bloqueado"));
        Assert.Equal(HttpStatusCode.OK, with.StatusCode);
        Assert.Equal(6m, await LooseAsync(database, floor.Setup, other, floor.Setup.VariantId, StockStatus.Available));
        Assert.Equal(
            "Pasillo bloqueado",
            await ScalarAsync<string>(database, "SELECT override_reason FROM wms.stock_movements WHERE document_type = 'Task'"));
    }

    [Fact]
    public async Task ABlockedBinIsRejectedByTheLedger()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", floor.Task.Lines[0].ToLocationId));

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 1));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.location.blocked", await CodeOfAsync(response));
        Assert.Equal(("Active", floor.Setup.Receiving), (await PlacaStatusAsync(database, floor.Unit), await PlacaLocationAsync(database, floor.Unit)));
        Assert.Equal(6m, await InsidePlacaAsync(database, floor.Unit));
    }

    [Fact]
    public async Task QuarantineInsideIs422NotReady()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s0 = await ArrangeAsync(database, factory);
        await CreateStorageBinAsync(s0, "S-01", priority: 9);
        var unit = await SeedPlacaAtDockAsync(
            database, factory, s0, new PlacaContent(s0.VariantId, 5), new PlacaContent(s0.VariantId, 1, StockStatus.Quarantine));
        var seeded = await SeedPlacaPutawayAsync(factory, s0, unit);
        using var client = await OperatorAsync(factory);
        var task = await NextAsync(client, s0.WarehouseId);

        var response = await ConfirmRawAsync(client, task, ConfirmBody(task, 1));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.handling_unit_not_ready", await CodeOfAsync(response));
        Assert.Equal(0L, await TaskMovementsAsync(database));
        Assert.Equal("InProgress", (await GetAsync(client, seeded.Id)).Status);
    }

    [Fact]
    public async Task ForeignTenantIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"{TasksUrl()}/{floor.Task.Id}/lines/{floor.Task.Lines[0].Id}/confirm")
        {
            Content = JsonContent.Create(ConfirmBody(floor.Task, 1)),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await stranger.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await TaskMovementsAsync(database));
    }

    [Fact]
    public async Task IsIdempotentByKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var key = Guid.NewGuid().ToString();
        // El mismo cuerpo (con la misma hora): otro cuerpo con la misma clave es 409.
        var body = ConfirmBody(floor.Task, 1);

        var first = await ConfirmRawAsync(floor.Client, floor.Task, body, key);
        var again = await ConfirmRawAsync(floor.Client, floor.Task, body, key);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal(1L, await TaskMovementsAsync(database));
        Assert.Equal(6m, await LooseAsync(database, floor.Setup, floor.Task.Lines[0].ToLocationId!.Value, floor.Setup.VariantId, StockStatus.Available));
    }

    [Fact]
    public async Task AcceptingASyncConflictRepeatsThePlacaMove()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var line = floor.Task.Lines[0];
        var bin = line.ToLocationId!.Value;
        // El confirm de la placa llegó con el reclamo perdido: la novedad guarda la línea, el muelle, la placa y una placa encontrada.
        var subject = new IncidentSubject(
            floor.Task.Id, line.Id, new LocationId(floor.Setup.Receiving), null, null, StockStatus.Received, null, 1, HandlingUnitId: floor.Unit);
        var conflict = await NumberAndSaveAsync(
            factory,
            floor.Setup,
            number => NewIncident(
                floor.Setup, number, IncidentType.SyncConflict, subject, reportedBy: Guid.CreateVersion7(), operationKey: Guid.NewGuid().ToString()));

        var response = await floor.Setup.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{conflict.Id}/resolve", new { version = 1, resolution = "AcceptIntoStock" }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(6m, await LooseAsync(database, floor.Setup, bin, floor.Setup.VariantId, StockStatus.Available));
        Assert.Equal(0m, await InsidePlacaAsync(database, floor.Unit));
        Assert.Equal(("Closed", bin), (await PlacaStatusAsync(database, floor.Unit), await PlacaLocationAsync(database, floor.Unit)));
        Assert.Equal(
            "Putaway", await ScalarAsync<string>(database, "SELECT reason FROM wms.stock_movements WHERE document_type = 'Incident'"));
    }
}
