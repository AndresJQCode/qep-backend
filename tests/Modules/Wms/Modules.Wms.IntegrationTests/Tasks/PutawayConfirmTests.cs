using System.Net;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;
using System.Net.Http.Json;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Confirmar, dividir y forzar el destino de un almacenamiento dirigido (spec T4 §5.4): escanear una sugerida no pide motivo,
/// otro bin sí, y lo recibido en el muelle queda <c>Available</c> en el bin.</summary>
public sealed class PutawayConfirmTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Floor(LedgerSetup Setup, Guid First, Guid Second, Guid Third, HttpClient Client, TaskDto Task);

    // 10 recibidas en el muelle, tres bins de almacenamiento con prioridades 9, 8 y 7 (el bin A-01-02 de la siembra queda cuarto) y la
    // tarea ya reclamada por un operario.
    private static async Task<Floor> ArrangeFloorAsync(Testcontainers.PostgreSql.PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        var first = await CreateStorageBinAsync(s, "S-01", priority: 9);
        var second = await CreateStorageBinAsync(s, "S-02", priority: 8);
        var third = await CreateStorageBinAsync(s, "S-03", priority: 7);
        await ReceiveAtDockAsync(factory, s, 10);
        await SeedPutawayAsync(factory, s);
        var client = await OperatorAsync(factory);
        return new Floor(s, first, second, third, client, await NextAsync(client, s.WarehouseId));
    }

    [Fact]
    public async Task ConfirmingASuggestedBinNeedsNoReason()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 10));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var done = await ReadAsync<TaskDto>(response);
        Assert.Equal("Done", done.Status);
        Assert.Equal(10m, await OnHandAtAsync(database, floor.First, floor.Setup.VariantId, StockStatus.Available));
    }

    [Fact]
    public async Task ConfirmingTheSecondSuggestionNeedsNoReason()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 10, to: floor.Second));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(10m, await OnHandAtAsync(database, floor.Second, floor.Setup.VariantId, StockStatus.Available));
        Assert.Equal(0m, await OnHandAtAsync(database, floor.First, floor.Setup.VariantId, StockStatus.Available));
        // Escanear la segunda sugerida es una sugerencia, no un forzado: el movimiento no lleva motivo.
        Assert.Null(await ScalarAsync<string?>(database, "SELECT override_reason FROM wms.stock_movements WHERE document_type = 'Task'"));
    }

    [Fact]
    public async Task AnotherBinWithoutReasonIs422LocationMismatch()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        // El bin de la siembra no está entre las tres sugeridas.
        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 10, to: floor.Setup.BinA));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.location_mismatch", await CodeOfAsync(response));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Task'"));
    }

    [Fact]
    public async Task AnotherBinWithReasonRecordsTheOverrideReason()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ConfirmRawAsync(
            floor.Client, floor.Task, ConfirmBody(floor.Task, 10, to: floor.Setup.BinA, overrideReason: "El pasillo estaba bloqueado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(10m, await OnHandAtAsync(database, floor.Setup.BinA, floor.Setup.VariantId, StockStatus.Available));
        Assert.Equal(
            "El pasillo estaba bloqueado",
            await ScalarAsync<string>(database, "SELECT override_reason FROM wms.stock_movements WHERE document_type = 'Task'"));
    }

    [Fact]
    public async Task MovesReceivedAtTheDockToAvailableAtTheBin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 4));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variant = floor.Setup.VariantId;
        Assert.Equal(6m, await OnHandAtAsync(database, floor.Setup.Receiving, variant, StockStatus.Received));
        Assert.Equal(4m, await OnHandAtAsync(database, floor.First, variant, StockStatus.Available));
        // Nada quedó «Received» en el bin: sería stock que nunca se vuelve pickable.
        Assert.Equal(0m, await OnHandAtAsync(database, floor.First, variant, StockStatus.Received));
        Assert.Equal(
            ("Putaway", "Received", "Available"),
            (await ScalarAsync<string>(database, "SELECT reason FROM wms.stock_movements WHERE document_type = 'Task'"),
                await ScalarAsync<string>(database, "SELECT from_status FROM wms.stock_movements WHERE document_type = 'Task'"),
                await ScalarAsync<string>(database, "SELECT to_status FROM wms.stock_movements WHERE document_type = 'Task'")));
    }

    [Fact]
    public async Task ABlockedBinIsRejectedByTheLedger()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", floor.First));

        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 10));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.location.blocked", await CodeOfAsync(response));
        Assert.Equal(10m, await OnHandAtAsync(database, floor.Setup.Receiving, floor.Setup.VariantId, StockStatus.Received));
    }

    [Fact]
    public async Task PartialConfirmationRecalculatesTheSuggestion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        Assert.Equal(floor.First, floor.Task.Lines[0].ToLocationId);

        // 7 de las 10 van a la segunda sugerida: ahora tiene de lo mismo, así que consolida y pasa a ser la primera para lo que falta.
        var response = await ConfirmRawAsync(floor.Client, floor.Task, ConfirmBody(floor.Task, 7, to: floor.Second));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await ReadAsync<TaskDto>(response);
        Assert.Equal(("InProgress", 3m, "Open"), (after.Status, after.Lines[0].QuantityRemaining, after.Lines[0].LineStatus));
        Assert.Equal(floor.Second, after.Lines[0].ToLocationId);
        Assert.Equal((floor.Second, "HoldsSameProduct"), (after.Lines[0].SuggestedLocations[0].LocationId, after.Lines[0].SuggestedLocations[0].Reason));
        Assert.Equal(floor.Second, await StoredDestinationAsync(database, floor.Task.Id));
        // Y lo que falta se confirma en la nueva primera sin motivo.
        var rest = await ConfirmRawAsync(floor.Client, after, ConfirmBody(after, 3));
        Assert.Equal(HttpStatusCode.OK, rest.StatusCode);
        Assert.Equal(10m, await OnHandAtAsync(database, floor.Second, floor.Setup.VariantId, StockStatus.Available));
    }

    [Fact]
    public async Task ShortWithoutDestinationAndFoundQuantityIs422NotA500()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // Sin ningún bin sano la línea no tiene destino sugerido.
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", s.BinA));
        await ReceiveAtDockAsync(factory, s, 10);
        await SeedPutawayAsync(factory, s);
        using var client = await OperatorAsync(factory);
        var task = await NextAsync(client, s.WarehouseId);
        Assert.Null(task.Lines[0].ToLocationId);

        var response = await ShortRawAsync(client, task.Id, task.Lines[0].Id, ShortBody(task.LeaseToken!.Value, 4), Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.location_invalid", await CodeOfAsync(response));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Task'"));
    }

    [Fact]
    public async Task AcceptingASyncConflictOnAPutawayLandsAvailable()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var line = floor.Task.Lines[0];
        var subject = new IncidentSubject(
            floor.Task.Id, line.Id, new LocationId(floor.Setup.Receiving), floor.Setup.VariantId, null, StockStatus.Received, null, 3);
        var conflict = await NumberAndSaveAsync(
            factory,
            floor.Setup,
            number => NewIncident(
                floor.Setup,
                number,
                IncidentType.SyncConflict,
                subject,
                reportedBy: Guid.CreateVersion7(),
                operationKey: Guid.NewGuid().ToString()));

        var response = await floor.Setup.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{conflict.Id}/resolve", new { version = 1, resolution = "AcceptIntoStock" }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var variant = floor.Setup.VariantId;
        Assert.Equal(3m, await OnHandAtAsync(database, floor.First, variant, StockStatus.Available));
        Assert.Equal(0m, await OnHandAtAsync(database, floor.First, variant, StockStatus.Received));
        Assert.Equal(7m, await OnHandAtAsync(database, floor.Setup.Receiving, variant, StockStatus.Received));
        Assert.Equal(
            "Putaway",
            await ScalarAsync<string>(database, "SELECT reason FROM wms.stock_movements WHERE document_type = 'Incident'"));
    }
}
