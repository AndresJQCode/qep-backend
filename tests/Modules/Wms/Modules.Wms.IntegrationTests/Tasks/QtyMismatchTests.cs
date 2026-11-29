using System.Net;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary><c>short</c> sobre un almacenamiento dirigido declara <c>QtyMismatch</c> (spec T4 §5.5, D-3): lo encontrado va al bin
/// planeado como <c>Available</c> y el <c>Count</c> de la clave del muelle verifica la diferencia (DA-18), no el piso.</summary>
public sealed class QtyMismatchTests
{
    private sealed record Floor(LedgerSetup Setup, Guid Bin, HttpClient Client, TaskDto Task, Guid Worker);

    // 10 recibidas en el muelle, un bin S-01 (el que se sugiere primero) y la tarea de 10 ya reclamada.
    private static async Task<Floor> ArrangeFloorAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        var bin = await CreateStorageBinAsync(s, "S-01", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        await SeedPutawayAsync(factory, s);
        var (worker, client) = await SeedOperatorAsync(factory);
        return new Floor(s, bin, client, await NextAsync(client, s.WarehouseId), worker);
    }

    private static Task<HttpResponseMessage> ShortAsync(
        Floor floor, decimal found, string type = "QtyMismatch", string? key = null) =>
        ShortRawAsync(
            floor.Client,
            floor.Task.Id,
            floor.Task.Lines[0].Id,
            ShortBody(floor.Task.LeaseToken!.Value, found, type),
            key ?? Guid.NewGuid().ToString());

    private static Task<long> Count(PostgreSqlContainer database, string table, string where = "true") =>
        ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table} WHERE {where}");

    [Fact]
    public async Task ShortMovesWhatWasFoundToThePlannedBin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var key = Guid.NewGuid().ToString();

        var response = await ShortAsync(floor, 4, key: key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await ReadAsync<TaskDto>(response);
        Assert.Equal("Done", dto.Status);
        Assert.Equal(("Short", 4m), (dto.Lines[0].LineStatus, dto.Lines[0].QuantityConfirmed));
        // Lo encontrado pasa de (muelle, Received) a (bin, Available) con el motivo del tipo.
        Assert.Equal(4m, await OnHandAtAsync(database, floor.Bin, floor.Setup.VariantId, StockStatus.Available));
        Assert.Equal(6m, await OnHandAtAsync(database, floor.Setup.Receiving, floor.Setup.VariantId, StockStatus.Received));
        Assert.Equal("Putaway", await ScalarAsync<string>(database, "SELECT reason FROM wms.stock_movements WHERE document_type = 'Task'"));
        var incident = Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal(("QtyMismatch", "Open", 10m, 4m), (incident.Type, incident.Status, incident.ExpectedQty, incident.ActualQty));
        Assert.Equal((floor.Worker, key), (incident.ReportedBy, incident.OperationKey));
        // El sujeto es el muelle y lo recibido: el Count verifica esa clave.
        Assert.Equal(
            (floor.Setup.Receiving, "Received"),
            (await ScalarAsync<Guid>(database, "SELECT location_id FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<string>(database, "SELECT stock_status FROM wms.incidents WHERE id = @id", ("id", incident.Id))));
        var count = await GetAsync(floor.Setup.Manager, Assert.NotNull(incident.VerificationTaskId));
        var line = Assert.Single(count.Lines);
        Assert.Equal(("Count", "Ready", floor.Setup.Receiving, "Received"), (count.Type, count.Status, line.FromLocationId, line.StockStatus));
    }

    [Fact]
    public async Task ShortWithZeroFoundOnlyReportsAndVerifiesTheDock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 0);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await ReadAsync<TaskDto>(response);
        Assert.Equal(("Done", "Short", 0m), (dto.Status, dto.Lines[0].LineStatus, dto.Lines[0].QuantityConfirmed));
        Assert.Equal(0L, await Count(database, "stock_movements", "document_type = 'Task'"));
        Assert.Equal(10m, await OnHandAtAsync(database, floor.Setup.Receiving, floor.Setup.VariantId, StockStatus.Received));
        Assert.Equal(0m, await OnHandAtAsync(database, floor.Bin, floor.Setup.VariantId, StockStatus.Available));
        var incident = Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal(("QtyMismatch", 10m, 0m), (incident.Type, incident.ExpectedQty, incident.ActualQty));
        Assert.NotNull(incident.VerificationTaskId);
        Assert.Equal(1L, await Count(database, "tasks", "type = 'Count'"));
    }

    [Fact]
    public async Task CountOfTheDockKeyProposesTheAdjustment()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        Assert.Equal(HttpStatusCode.OK, (await ShortAsync(floor, 4)).StatusCode);
        var (counter, counterClient) = await SeedCounterAsync(factory);
        using var _k = counterClient;
        var count = await ReadAsync<TaskDto>(await NextRawAsync(counterClient, floor.Setup.WarehouseId));
        Assert.Equal("Count", count.Type);
        var movements = await Count(database, "stock_movements");

        // Quedaban 6 en el muelle según el sistema; el contador cuenta 2: faltan 4 que nadie movió ni se ajustaron en el piso.
        var response = await CountRawAsync(
            counterClient,
            count.Id,
            count.Lines[0].Id,
            CountBody(count.LeaseToken!.Value, floor.Setup.Receiving, 2),
            Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            ("CountVariance", "Proposed", -4m, floor.Setup.Receiving),
            (await ScalarAsync<string>(database, "SELECT reason FROM wms.adjustments"),
             await ScalarAsync<string>(database, "SELECT status FROM wms.adjustments"),
             await ScalarAsync<decimal>(database, "SELECT quantity_delta FROM wms.adjustment_lines"),
             await ScalarAsync<Guid>(database, "SELECT location_id FROM wms.adjustment_lines")));
        // El conteo nunca escribe al ledger: el ajuste lo hará el supervisor.
        Assert.Equal(movements, await Count(database, "stock_movements"));
        Assert.Equal(6m, await OnHandAtAsync(database, floor.Setup.Receiving, floor.Setup.VariantId, StockStatus.Received));
        Assert.NotEqual(Guid.Empty, counter);
    }

    [Theory]
    [InlineData("ShortMove")]
    [InlineData("LocationMismatch")]
    [InlineData("LocationFull")]
    public async Task ShortMoveIsNotAllowedOnAPutawayTask(string type)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ShortAsync(floor, 4, type);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.incident.type_not_allowed", await CodeOfAsync(response));
        Assert.Equal(0L, await Count(database, "incidents"));
        Assert.Equal(0L, await Count(database, "stock_movements", "document_type = 'Task'"));
    }

    [Fact]
    public async Task QtyMismatchIsNotAllowedOnAMoveTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await TaskTestSupport.CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 5)]));
        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var task = await NextAsync(client, s.WarehouseId);

        var response = await ShortRawAsync(
            client, task.Id, task.Lines[0].Id, ShortBody(task.LeaseToken!.Value, 2, "QtyMismatch"), Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.incident.type_not_allowed", await CodeOfAsync(response));
        Assert.Equal(0L, await Count(database, "incidents"));
    }
}
