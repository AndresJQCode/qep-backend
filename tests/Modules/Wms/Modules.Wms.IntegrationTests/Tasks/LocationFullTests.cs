using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>«Ubicación llena» en un almacenamiento dirigido (spec T4 §5.5): la novedad lleva el bin lleno como sujeto, pide su
/// <c>Count</c>, la línea se re-sugiere sin ningún bin reportado lleno y el ledger no se toca.</summary>
public sealed class LocationFullTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Floor(LedgerSetup Setup, Guid[] Bins, HttpClient Client, TaskDto Task, Guid Worker);

    // 10 recibidas en el muelle, cuatro bins de almacenamiento con prioridades 9, 8, 7 y 6 (el bin A-01-02 de la siembra queda
    // último), una tarea de una línea y el operario que ya la reclamó (le sugiere S-01, S-02 y S-03).
    private static async Task<Floor> ArrangeFloorAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        var created = new List<Guid>();
        for (var index = 1; index <= 4; index++)
        {
            created.Add(await CreateStorageBinAsync(s, $"S-0{index}", priority: 10 - index));
        }

        await ReceiveAtDockAsync(factory, s, 10);
        await SeedPutawayAsync(factory, s);
        var (worker, client) = await SeedOperatorAsync(factory);
        return new Floor(s, [.. created], client, await NextAsync(client, s.WarehouseId), worker);
    }

    private static Task<long> CountOf(PostgreSqlContainer database, string table, string where = "true") =>
        ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table} WHERE {where}");

    [Fact]
    public async Task ReportsTheFullBinCreatesTheIncidentAndTheCount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var key = Guid.NewGuid().ToString();

        var response = await LocationFullRawAsync(
            floor.Client, floor.Task.Id, floor.Task.Lines[0].Id, LocationFullBody(floor.Task, floor.Bins[0], note: "No cabe"), key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await ReadAsync<TaskDto>(response);
        Assert.Equal(floor.Task.Version + 1, dto.Version);
        Assert.Equal(("InProgress", "Open"), (dto.Status, dto.Lines[0].LineStatus));
        var incident = Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal(("LocationFull", "Open", floor.Worker, key), (incident.Type, incident.Status, incident.ReportedBy, incident.OperationKey));
        Assert.Equal(floor.Task.Lines[0].Id, incident.SourceTaskLineId);
        // El sujeto es el bin lleno, disponible: no el muelle donde está lo recibido.
        Assert.Equal(
            (floor.Bins[0], "Available", floor.Setup.VariantId),
            (await ScalarAsync<Guid>(database, "SELECT location_id FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<string>(database, "SELECT stock_status FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<Guid>(database, "SELECT variant_id FROM wms.incidents WHERE id = @id", ("id", incident.Id))));
        Assert.Equal("No cabe", await ScalarAsync<string>(database, "SELECT note FROM wms.incidents WHERE id = @id", ("id", incident.Id)));
        // Pide el Count ciego del bin: ya está enlazado y es un Count publicado, del sistema, de esa clave.
        var countId = Assert.NotNull(incident.VerificationTaskId);
        var count = await GetAsync(floor.Setup.Manager, countId);
        Assert.Equal(("Count", "Ready", "Incident", incident.Id), (count.Type, count.Status, count.SourceType, count.SourceId));
        var line = Assert.Single(count.Lines);
        Assert.Equal((floor.Bins[0], "Available", "V1"), (line.FromLocationId, line.StockStatus, line.VariantCode));
    }

    [Fact]
    public async Task ReSuggestsExcludingEveryBinReportedFullForTheLine()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        Assert.Equal(floor.Bins[..3], floor.Task.Lines[0].SuggestedLocations.Select(value => value.LocationId));

        var afterFirst = await LocationFullAsync(floor.Client, floor.Task, floor.Bins[0]);
        var afterSecond = await LocationFullAsync(floor.Client, afterFirst, floor.Bins[1]);

        Assert.Equal(floor.Bins[1..4], afterFirst.Lines[0].SuggestedLocations.Select(value => value.LocationId));
        Assert.Equal(floor.Bins[1], afterFirst.Lines[0].ToLocationId);
        // Sin ninguno de los dos reportados llenos: quedan el tercero, el cuarto y el bin sembrado.
        Assert.Equal(
            [floor.Bins[2], floor.Bins[3], floor.Setup.BinA],
            afterSecond.Lines[0].SuggestedLocations.Select(value => value.LocationId));
        Assert.Equal(floor.Bins[2], afterSecond.Lines[0].ToLocationId);
        Assert.Equal(floor.Bins[2], await StoredDestinationAsync(database, floor.Task.Id));
        Assert.Equal([floor.Bins[2], floor.Bins[3], floor.Setup.BinA], await StoredSuggestionsAsync(database, floor.Task.Id));
        Assert.Equal(2, (await IncidentsOfTaskAsync(database, floor.Task.Id)).Count);
    }

    [Fact]
    public async Task AFullBinReportedTwiceIsNotSuggestedAgainAndSharesTheOpenCount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var first = await LocationFullAsync(floor.Client, floor.Task, floor.Bins[0]);
        var again = await LocationFullAsync(floor.Client, first, floor.Bins[0]);

        Assert.DoesNotContain(floor.Bins[0], again.Lines[0].SuggestedLocations.Select(value => value.LocationId));
        // Cada reporte con su clave deja su novedad, pero comparten el Count abierto de la clave.
        Assert.Equal(2, (await IncidentsOfTaskAsync(database, floor.Task.Id)).Count);
        Assert.Equal(1L, await CountOf(database, "tasks", "type = 'Count'"));
    }

    [Fact]
    public async Task LeavesNoSuggestionWhenNothingIsLeft()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // El otro bin candidato (A-01-02) está bloqueado: al reportar lleno el único que queda, no hay a dónde sugerir.
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", s.BinA));
        var only = await CreateStorageBinAsync(s, "S-01", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        var seeded = await SeedPutawayAsync(factory, s);
        using var client = await OperatorAsync(factory);
        var task = await NextAsync(client, s.WarehouseId);
        Assert.Equal(only, task.Lines[0].ToLocationId);

        var after = await LocationFullAsync(client, task, only);

        Assert.Equal("InProgress", after.Status);
        Assert.Null(after.Lines[0].ToLocationId);
        Assert.Empty(after.Lines[0].SuggestedLocations);
        Assert.Empty(await StoredSuggestionsAsync(database, seeded.Id));
        Assert.Null(await StoredDestinationAsync(database, seeded.Id));
    }

    [Theory]
    [InlineData("Blocked")]
    [InlineData("Counting")]
    public async Task ABinThatIsNotActiveReportedFullIsIgnoredSilently(string status)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        // El bin sugerido se bloquea (o se pone en conteo) después de que el operario lo recibió, y el operario lo reporta lleno.
        await ExecuteAsync(database, "UPDATE wms.locations SET status = @status WHERE id = @id", ("status", status), ("id", floor.Bins[0]));

        var response = await LocationFullRawAsync(
            floor.Client, floor.Task.Id, floor.Task.Lines[0].Id, LocationFullBody(floor.Task, floor.Bins[0], note: "No cabe"), Guid.NewGuid().ToString());

        // La respuesta es la del camino normal: 200 con la tarea (versión +1) y la sugerencia recalculada sin ese bin.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await ReadAsync<TaskDto>(response);
        Assert.Equal(floor.Task.Version + 1, dto.Version);
        Assert.Equal(("InProgress", "Open"), (dto.Status, dto.Lines[0].LineStatus));
        Assert.DoesNotContain(floor.Bins[0], dto.Lines[0].SuggestedLocations.Select(value => value.LocationId));
        Assert.Equal(floor.Bins[1], dto.Lines[0].ToLocationId);
        // Ni novedad LocationFull ni Count de verificación.
        Assert.Equal(0L, await CountOf(database, "incidents", "type = 'LocationFull'"));
        Assert.Equal(0L, await CountOf(database, "incidents"));
        Assert.Equal(0L, await CountOf(database, "tasks", "type = 'Count'"));
    }

    [Fact]
    public async Task RejectsAMoveTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await TaskTestSupport.CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        var move = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 5)]));
        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var task = await NextAsync(client, s.WarehouseId);
        Assert.Equal(move.Id, task.Id);

        var response = await LocationFullRawAsync(
            client, task.Id, task.Lines[0].Id, LocationFullBody(task, destination), Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.invalid_transition", await CodeOfAsync(response));
        Assert.Equal(0L, await CountOf(database, "incidents"));
    }

    [Fact]
    public async Task RejectsAClosedLine()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var bin = await CreateStorageBinAsync(s, "S-01", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        // Dos líneas: confirmar la primera la cierra y la tarea sigue en curso, con su lease vigente.
        await SeedPutawayLinesAsync(factory, s, 5, 5);
        var (_, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var task = await NextAsync(client, s.WarehouseId);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmRawAsync(client, task, ConfirmBody(task, 5))).StatusCode);

        var response = await LocationFullRawAsync(
            client, task.Id, task.Lines[0].Id, LocationFullBody(task, bin), Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.invalid_transition", await CodeOfAsync(response));
        Assert.Equal(0L, await CountOf(database, "incidents"));
    }

    [Fact]
    public async Task RejectsAVirtualOrForeignLocation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var other = await CreateWarehouseAsync(floor.Setup.Manager, "MED");
        var foreign = (await CreateBinAsync(floor.Setup.Manager, other.Id, "A", "A-01-01")).Id;
        var version = (await GetAsync(floor.Setup.Manager, floor.Task.Id)).Version;

        foreach (var location in new[] { floor.Setup.Supplier, floor.Setup.Receiving, foreign, Guid.NewGuid() })
        {
            var response = await LocationFullRawAsync(
                floor.Client,
                floor.Task.Id,
                floor.Task.Lines[0].Id,
                LocationFullBody(floor.Task, location),
                Guid.NewGuid().ToString());

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("wms.task.location_invalid", await CodeOfAsync(response));
        }

        Assert.Equal(0L, await CountOf(database, "incidents"));
        Assert.Equal(version, (await GetAsync(floor.Setup.Manager, floor.Task.Id)).Version);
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
        var body = LocationFullBody(floor.Task, floor.Bins[0]);

        var first = await LocationFullRawAsync(floor.Client, floor.Task.Id, floor.Task.Lines[0].Id, body, key);
        var second = await LocationFullRawAsync(floor.Client, floor.Task.Id, floor.Task.Lines[0].Id, body, key);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((await ReadAsync<TaskDto>(first)).Version, (await ReadAsync<TaskDto>(second)).Version);
        Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal(floor.Task.Version + 1, (await GetAsync(floor.Setup.Manager, floor.Task.Id)).Version);
    }

    [Fact]
    public async Task LeaseLostSavesASyncConflictWithoutTheToken()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var (workerB, clientB) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        clientB.Dispose();
        var current = await GetAsync(floor.Setup.Manager, floor.Task.Id);
        await ActionAsync(
            floor.Setup.Manager, floor.Task.Id, "assign", new { memberId = workerB, version = current.Version, reason = "Cambio de turno" });
        var before = await GetAsync(floor.Setup.Manager, floor.Task.Id);
        var key = Guid.NewGuid().ToString();

        var response = await LocationFullRawAsync(
            floor.Client, floor.Task.Id, floor.Task.Lines[0].Id, LocationFullBody(floor.Task, floor.Bins[0]), key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.task.lease_lost", await CodeOfAsync(response));
        var conflict = Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal(("SyncConflict", "Open", floor.Worker, key), (conflict.Type, conflict.Status, conflict.ReportedBy, conflict.OperationKey));
        var payload = JsonNode.Parse(conflict.RawPayload!)!.AsObject();
        Assert.Equal("location-full", payload["action"]!.GetValue<string>());
        Assert.Equal(floor.Bins[0], payload["locationId"]!.GetValue<Guid>());
        Assert.False(payload.ContainsKey("leaseToken"));
        Assert.Equal(before.Version, (await GetAsync(floor.Setup.Manager, floor.Task.Id)).Version);
        Assert.Equal(0L, await CountOf(database, "tasks", "type = 'Count'"));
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
            HttpMethod.Post, $"{TasksUrl(OtherTenantId)}/{floor.Task.Id}/lines/{floor.Task.Lines[0].Id}/location-full")
        {
            Content = JsonContent.Create(LocationFullBody(floor.Task, floor.Bins[0])),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await stranger.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await CountOf(database, "incidents"));
    }

    [Fact]
    public async Task AnOperatorWithoutThePutawayPermissionIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        // Ve documentos (la ruta lo exige) pero no tiene wms.putaway.perform, el permiso del tipo de la tarea.
        var (_, reader) = await SeedMemberAsync(factory, SecondOperatorSubject, WmsPermissions.DocumentRead);
        using var _r = reader;

        var response = await LocationFullRawAsync(
            reader, floor.Task.Id, floor.Task.Lines[0].Id, LocationFullBody(floor.Task, floor.Bins[0]), Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await CountOf(database, "incidents"));
    }

    [Fact]
    public async Task NoLedgerCallIsMade()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var movements = await CountOf(database, "stock_movements");
        var dock = await OnHandAtAsync(database, floor.Setup.Receiving, floor.Setup.VariantId, StockStatus.Received);

        await LocationFullAsync(floor.Client, floor.Task, floor.Bins[0]);

        Assert.Equal(movements, await CountOf(database, "stock_movements"));
        Assert.Equal(0L, await CountOf(database, "stock_movements", "document_type = 'Task'"));
        Assert.Equal(dock, await OnHandAtAsync(database, floor.Setup.Receiving, floor.Setup.VariantId, StockStatus.Received));
        Assert.Equal(0m, await OnHandAtAsync(database, floor.Bins[0], floor.Setup.VariantId, StockStatus.Available));
    }

    [Fact]
    public async Task ConfirmingAfterAFullBinGoesToTheNewSuggestionWithoutReason()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        var after = await LocationFullAsync(floor.Client, floor.Task, floor.Bins[0]);

        var response = await ConfirmRawAsync(floor.Client, after, ConfirmBody(after, 10));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(10m, await OnHandAtAsync(database, floor.Bins[1], floor.Setup.VariantId, StockStatus.Available));
        Assert.Null(await ScalarAsync<string?>(database, "SELECT override_reason FROM wms.stock_movements WHERE document_type = 'Task'"));
    }
}
