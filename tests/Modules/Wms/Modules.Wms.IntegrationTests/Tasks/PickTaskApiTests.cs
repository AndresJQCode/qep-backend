using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.Infrastructure.Workers;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T6 §5.5, §6.1 y §6.3 contra el esquema real: tomar (bin → <c>HANDLING</c>) y entregar (<c>HANDLING</c> → estación de
/// empaque) un <c>Pick</c> sembrado por el repositorio, sin pedido de salida (Bloque 2), y lo que la ficha y el tablero muestran.</summary>
public sealed class PickTaskApiTests
{
    private const string Device = "zebra-01";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>10 unidades en A-01-02, la ubicación HANDLING de la bodega, una estación de empaque PACK-1 y un operario que recoge.</summary>
    private sealed record Floor(LedgerSetup Setup, Guid Handling, Guid Packing, Guid Worker, HttpClient Client);

    private static async Task<Floor> ArrangeFloorAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 10);
        var locations = await ListLocationsAsync(s.Manager, s.WarehouseId);
        var handling = locations.Single(location => location.Role == "Handling").Id;
        var zone = locations.Single(location => location.Code == "A").Id;
        var response = await s.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{s.WarehouseId}/locations",
            new LocationRequest(zone, "PACK-1", "Bin", "Packing", false, false, null, null, null, 0, null),
            Ct);
        response.EnsureSuccessStatusCode();
        var packing = (await response.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
        var (worker, client) = await SeedPickerAsync(factory);
        return new Floor(s, handling, packing, worker, client);
    }

    private static Task<(Guid MemberId, HttpClient Client)> SeedPickerAsync(QepApiFactory factory, string subject = OperatorSubject) =>
        SeedMemberAsync(factory, subject, WmsPermissions.DocumentRead, WmsPermissions.PickPerform);

    /// <summary>Siembra el picking y el operario lo pide con «siguiente»: vuelve con su token.</summary>
    private static async Task<TaskDto> ClaimedPickAsync(QepApiFactory factory, Floor f, WarehouseTask pick)
    {
        await SaveAsync(factory, pick);
        var response = await NextRawAsync(f.Client, f.Setup.WarehouseId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var task = await ReadAsync<TaskDto>(response);
        Assert.Equal(pick.Id, task.Id);
        return task;
    }

    private static object TakeBody(TaskDto task, decimal quantity, int line = 0, Guid? from = null, Guid? lot = null, Guid? token = null) =>
        new
        {
            leaseToken = token ?? task.LeaseToken,
            fromLocationId = from ?? task.Lines[line].FromLocationId,
            lotId = lot,
            quantity,
            occurredAt = DateTimeOffset.UtcNow,
            deviceId = Device,
        };

    private static object DeliverBody(TaskDto task, Guid to, Guid? token = null) =>
        new { leaseToken = token ?? task.LeaseToken, toLocationId = to, occurredAt = DateTimeOffset.UtcNow, deviceId = Device };

    private static async Task<HttpResponseMessage> PostKeyedAsync(HttpClient client, string url, object body, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> TakeRawAsync(HttpClient client, TaskDto task, object body, int line = 0, string? key = null) =>
        PostKeyedAsync(client, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[line].Id}/take", body, key);

    private static Task<HttpResponseMessage> DeliverRawAsync(HttpClient client, TaskDto task, object body, string? key = null) =>
        PostKeyedAsync(client, $"{TasksUrl()}/{task.Id}/deliver", body, key);

    private static async Task<TaskDto> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await ReadAsync<TaskDto>(response);
    }

    private static async Task<string> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.GetProperty("code").GetString()!;
    }

    private static Task<decimal> AtAsync(PostgreSqlContainer database, LedgerSetup s, Guid location) =>
        OnHandAsync(database, location, s.VariantId, StockStatus.Available);

    private static Task<decimal> ReservedAsync(PostgreSqlContainer database, LedgerSetup s, Guid location) =>
        ScalarAsync<decimal>(
            database,
            "SELECT coalesce(sum(reserved), 0) FROM wms.stock_balances WHERE location_id = @l AND variant_id = @v AND status = 'Available'",
            ("l", location),
            ("v", s.VariantId));

    /// <summary>Abre una asignación (fila con ubicación) y la aparta en el ledger, como lo hace la estrategia de T5.</summary>
    private static async Task<Guid> AllocateAsync(QepApiFactory factory, LedgerSetup s, Guid location, decimal quantity)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var ledger = scope.ServiceProvider.GetRequiredService<IInventoryLedger>();
        var reservation = Reservation.OpenLocated(
            s.TenantId, s.OwnerId, s.WarehouseId, s.VariantId, location, null, quantity, InventoryDocumentTypes.Order,
            Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow);

        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        dbContext.Set<Reservation>().Add(reservation);
        await ledger.PostAsync(
            new LedgerBatch(
                s.TenantId,
                Guid.CreateVersion7(),
                Guid.NewGuid().ToString(),
                new LedgerActor(Guid.Parse(SubjectId), LedgerActorType.Human, null),
                [],
                [new ReservationShift(new StockKey(s.OwnerId, location, s.VariantId, null, StockStatus.Available), quantity)]),
            Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return reservation.Id;
    }

    [Fact]
    public async Task TakingCarriesQuantityToHandling()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));

        var taken = await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 3)));

        Assert.Equal((7m, 3m), (await AtAsync(database, f.Setup, f.Setup.BinA), await AtAsync(database, f.Setup, f.Handling)));
        Assert.Equal(("InProgress", 3m, "Packing"), (taken.Status, taken.QuantityInHand, taken.DeliveryKind));
        Assert.Equal((3m, 3m, 2m, "Open"), (taken.Lines[0].QuantityTaken, taken.Lines[0].QuantityInHand, taken.Lines[0].QuantityRemaining, taken.Lines[0].LineStatus));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM wms.stock_movements WHERE document_id = @t AND reason = 'Pick'",
                ("t", task.Id)));
    }

    [Fact]
    public async Task APartialTakeFollowsTheReservationRest()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var reservation = await AllocateAsync(factory, f.Setup, f.Setup.BinA, 5);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup, reservationId: reservation));

        await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 2)));

        // La asignación viaja con lo tomado: 2 apartadas en HANDLING, 3 siguen en el bin, y la línea sigue al resto.
        Assert.Equal((3m, 2m), (await ReservedAsync(database, f.Setup, f.Setup.BinA), await ReservedAsync(database, f.Setup, f.Handling)));
        var lineReservation = await ScalarAsync<Guid>(
            database, "SELECT reservation_id FROM wms.task_lines WHERE id = @id", ("id", task.Lines[0].Id));
        Assert.NotEqual(reservation, lineReservation);
        Assert.Equal(f.Setup.BinA, await ScalarAsync<Guid>(database, "SELECT location_id FROM wms.reservations WHERE id = @id", ("id", lineReservation)));
        Assert.Equal(f.Handling, await ScalarAsync<Guid>(database, "SELECT location_id FROM wms.reservations WHERE id = @id", ("id", reservation)));
    }

    // Foco de revisión 3: un lote escaneado distinto del de la línea es 422 y no mueve nada.
    [Fact]
    public async Task TakingAnotherLotIs422AndMovesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var lot = await CreateLotAsync(factory, f.Setup, f.Setup.VariantId, "L-1");
        var other = await CreateLotAsync(factory, f.Setup, f.Setup.VariantId, "L-2");
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup, lot: lot));

        var response = await TakeRawAsync(f.Client, task, TakeBody(task, 1, lot: other));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.lot_mismatch", await CodeOfAsync(response));
        Assert.Equal((10m, 0m), (await AtAsync(database, f.Setup, f.Setup.BinA), await AtAsync(database, f.Setup, f.Handling)));
    }

    [Fact]
    public async Task TakingFromAnotherLocationIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));

        var response = await TakeRawAsync(f.Client, task, TakeBody(task, 1, from: f.Packing));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.location_mismatch", await CodeOfAsync(response));
    }

    [Fact]
    public async Task DeliveringToANonPackingLocationIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var storage = await CreateDestinationAsync(f.Setup);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 2)));

        foreach (var to in new[] { storage, f.Handling, f.Setup.Supplier, Guid.CreateVersion7() })
        {
            var response = await DeliverRawAsync(f.Client, task, DeliverBody(task, to));

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("wms.task.location_invalid", await CodeOfAsync(response));
        }

        Assert.Equal(2m, await AtAsync(database, f.Setup, f.Handling));
    }

    // Foco de revisión 4: la estación bloqueada la frena el ledger, y la tarea no cambia: la mercancía sigue en la mano.
    [Fact]
    public async Task DeliveringToABlockedPackingStationIs422AndKeepsTheStockInHand()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        var taken = await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 2)));
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", f.Packing));

        var response = await DeliverRawAsync(f.Client, task, DeliverBody(task, f.Packing));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.location.blocked", await CodeOfAsync(response));
        var after = await GetAsync(f.Client, task.Id);
        Assert.Equal(("InProgress", 2m, taken.Version), (after.Status, after.QuantityInHand, after.Version));
        Assert.Equal((2m, 0m), (await AtAsync(database, f.Setup, f.Handling), await AtAsync(database, f.Setup, f.Packing)));
    }

    [Fact]
    public async Task DeliveringClosesThePickDone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 5)));

        var delivered = await OkAsync(await DeliverRawAsync(f.Client, task, DeliverBody(task, f.Packing)));

        Assert.Equal(("Done", 0m), (delivered.Status, delivered.QuantityInHand));
        Assert.Equal((5m, 5m), (delivered.Lines[0].QuantityTaken, delivered.Lines[0].QuantityConfirmed));
        Assert.Equal(
            (5m, 0m, 5m),
            (await AtAsync(database, f.Setup, f.Setup.BinA), await AtAsync(database, f.Setup, f.Handling), await AtAsync(database, f.Setup, f.Packing)));
    }

    [Fact]
    public async Task ConfirmOnAPickIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));

        var response = await PostKeyedAsync(
            f.Client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm",
            new
            {
                leaseToken = task.LeaseToken, fromLocationId = f.Setup.BinA, toLocationId = f.Packing, quantity = 1,
                occurredAt = DateTimeOffset.UtcNow, deviceId = Device,
            });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.invalid_transition", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ShortOnAPickTakesWhatWasFoundAndOpensACount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));

        var shorted = await OkAsync(await PostKeyedAsync(
            f.Client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/short",
            new
            {
                leaseToken = task.LeaseToken, quantityFound = 2, incidentType = "ShortPick", occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            }));

        // Lo encontrado va a HANDLING: la línea queda Short con 2 en la mano y la tarea sigue en curso hasta entregar.
        Assert.Equal(("Short", 2m, 2m), (shorted.Lines[0].LineStatus, shorted.Lines[0].QuantityTaken, shorted.Lines[0].QuantityInHand));
        Assert.Equal("InProgress", shorted.Status);
        Assert.Equal((8m, 2m), (await AtAsync(database, f.Setup, f.Setup.BinA), await AtAsync(database, f.Setup, f.Handling)));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.incidents WHERE type = 'ShortPick'"));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE type = 'Count'"));
    }

    [Fact]
    public async Task ForeignTenantIs403OnTakeAndDeliver()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);

        var take = await PostKeyedAsync(stranger, $"{TasksUrl(OtherTenantId)}/{task.Id}/lines/{task.Lines[0].Id}/take", TakeBody(task, 1));
        var deliver = await PostKeyedAsync(stranger, $"{TasksUrl(OtherTenantId)}/{task.Id}/deliver", DeliverBody(task, f.Packing));

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (take.StatusCode, deliver.StatusCode));
        Assert.Equal(0m, await AtAsync(database, f.Setup, f.Handling));
    }

    [Fact]
    public async Task TakeAndDeliverAreIdempotentByKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        var body = TakeBody(task, 2);
        var takeKey = Guid.NewGuid().ToString();
        var deliverKey = Guid.NewGuid().ToString();

        var first = await OkAsync(await TakeRawAsync(f.Client, task, body, key: takeKey));
        var again = await TakeRawAsync(f.Client, task, body, key: takeKey);
        var otherBody = await TakeRawAsync(f.Client, task, TakeBody(task, 1), key: takeKey);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.Version, (await ReadAsync<TaskDto>(again)).Version);
        Assert.Equal(HttpStatusCode.Conflict, otherBody.StatusCode);
        Assert.Equal(2m, await AtAsync(database, f.Setup, f.Handling));

        var deliverBody = DeliverBody(task, f.Packing);
        await OkAsync(await DeliverRawAsync(f.Client, task, deliverBody, key: deliverKey));
        var deliverAgain = await DeliverRawAsync(f.Client, task, deliverBody, key: deliverKey);

        Assert.Equal(HttpStatusCode.OK, deliverAgain.StatusCode);
        Assert.Equal((0m, 2m), (await AtAsync(database, f.Setup, f.Handling), await AtAsync(database, f.Setup, f.Packing)));
        Assert.Equal(
            2L,
            await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_id = @t", ("t", task.Id)));
    }

    [Fact]
    public async Task PickWithoutThePermissionIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        // Con algo en la mano, para que la entrega negada tenga qué mover.
        var taken = await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 2)));
        // La misma persona, con un rol que mueve mercancía pero no recoge pedidos.
        using var mover = CreateClient(factory, OperatorSubject, TenantId, WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform);

        var take = await TakeRawAsync(mover, task, TakeBody(task, 1));
        var deliver = await DeliverRawAsync(mover, task, DeliverBody(task, f.Packing));

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (take.StatusCode, deliver.StatusCode));
        // Como con el tenant ajeno: nada se movió y la tarea sigue igual.
        Assert.Equal((8m, 2m, 0m), (
            await AtAsync(database, f.Setup, f.Setup.BinA),
            await AtAsync(database, f.Setup, f.Handling),
            await AtAsync(database, f.Setup, f.Packing)));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_id = @t", ("t", task.Id)));
        var after = await GetAsync(f.Setup.Manager, task.Id);
        Assert.Equal((taken.Version, "InProgress", 2m), (after.Version, after.Status, after.QuantityInHand));
    }

    // V-18: el deliver con el lease perdido deja la novedad SyncConflict sin línea (es de la tarea) y responde el 409 de siempre.
    [Fact]
    public async Task ALostLeaseDeliverRecordsASyncConflictWithoutLine()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 2)));

        var response = await DeliverRawAsync(f.Client, task, DeliverBody(task, f.Packing, token: Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.task.lease_lost", await CodeOfAsync(response));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                database,
                "SELECT count(*) FROM wms.incidents WHERE type = 'SyncConflict' AND source_task_id = @t AND source_task_line_id IS NULL",
                ("t", task.Id)));
        Assert.Equal(2m, await AtAsync(database, f.Setup, f.Handling));
    }

    [Fact]
    public async Task TheBoardListsNeedsRecoveryEvenWhenEmpty()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await s.Manager.GetAsync($"{TasksUrl()}/summary?warehouseId={s.WarehouseId}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var board = await ReadAsync<TaskBoardDto>(response);
        Assert.Equal(0, board.ByStatus.Single(slice => slice.Status == "NeedsRecovery").Count);
        Assert.Equal(0, board.ByType.Single(slice => slice.Type == "Pick").Open);
        Assert.Empty(board.Recovery);
    }

    // Foco de revisión 5 y V-5: un Pick reasignado que nadie reclama queda Assigned con la mercancía en la mano y sin lease; el tablero
    // lo lista en recovery junto a la NeedsRecovery, con su estado.
    [Fact]
    public async Task TheBoardRecoveryListsAnAssignedPickWithStockInHand()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var (first, _) = await SeedPickerAsync(factory);
        var (second, _) = await SeedPickerAsync(factory, SecondOperatorSubject);
        var recovering = RecoveringPick(s, first);
        var reassigned = RecoveringPick(s, first, taken: 3);
        reassigned.Assign(second, Guid.CreateVersion7(), "se fue a casa", DateTimeOffset.UtcNow.AddMinutes(20));
        var working = HoldingPick(s, second);
        await SaveAsync(factory, recovering, reassigned);
        await SaveAsync(factory, working);

        var board = await ReadAsync<TaskBoardDto>(await s.Manager.GetAsync($"{TasksUrl()}/summary?warehouseId={s.WarehouseId}", Ct));

        Assert.Equal(
            [
                (recovering.Id, "NeedsRecovery", (Guid?)first, 2m),
                (reassigned.Id, "Assigned", (Guid?)second, 3m),
            ],
            board.Recovery.Select(row => (row.TaskId, row.Status, row.MemberId, row.QuantityInHand)));
        Assert.All(board.Recovery, row => Assert.Equal("Pick", row.Type));
        Assert.Equal(recovering.Number, board.Recovery[0].TaskNumber);
        Assert.Equal(1, board.ByStatus.Single(slice => slice.Status == "NeedsRecovery").Count);
    }

    [Fact]
    public async Task TaskDtoShowsWhatIsInHandPerLineAndInTotal()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup, quantities: [4m, 3m]));
        await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 4, line: 0)));
        await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 1, line: 1), line: 1));

        var dto = await GetAsync(f.Setup.Manager, task.Id);

        Assert.Equal((5m, "Packing"), (dto.QuantityInHand, dto.DeliveryKind));
        Assert.Equal(
            [(4m, 4m, 0m, "Done"), (1m, 1m, 2m, "Open")],
            dto.Lines.Select(line => (line.QuantityTaken, line.QuantityInHand, line.QuantityRemaining, line.LineStatus)));
        var summary = Assert.Single((await ReadAsync<TaskPageDto>(
            await f.Setup.Manager.GetAsync($"{TasksUrl()}?warehouseId={f.Setup.WarehouseId}&type=Pick", Ct))).Items);
        Assert.Equal(5m, summary.QuantityInHand);
    }

    // Movida de la tarea 2.3: la recuperación de punta a punta. El barrido deja el picking en NeedsRecovery, el supervisor lo reasigna con
    // motivo, la otra persona lo reclama y entrega lo que estaba en la mano.
    [Fact]
    public async Task AssigningANeedsRecoveryTaskLetsTheNewOperatorDeliver()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var f = await ArrangeFloorAsync(database, factory);
        var task = await ClaimedPickAsync(factory, f, NewPick(f.Setup));
        await OkAsync(await TakeRawAsync(f.Client, task, TakeBody(task, 5)));
        var sweeper = factory.Services.GetServices<IHostedService>().OfType<TaskLeaseSweeper>().Single();
        await sweeper.RunOnceAsync(DateTimeOffset.UtcNow.AddMinutes(16), Ct);
        var (other, otherClient) = await SeedPickerAsync(factory, SecondOperatorSubject);
        var recovering = await GetAsync(f.Setup.Manager, task.Id);
        Assert.Equal(("NeedsRecovery", 5m), (recovering.Status, recovering.QuantityInHand));

        await ActionAsync(f.Setup.Manager, task.Id, "assign", new { memberId = other, reason = "se fue a casa", version = recovering.Version });
        var claimed = await ActionAsync(otherClient, task.Id, "claim", new { deviceId = Device });
        var delivered = await OkAsync(await DeliverRawAsync(otherClient, claimed, DeliverBody(claimed, f.Packing)));

        Assert.Equal("Done", delivered.Status);
        Assert.Equal((0m, 5m), (await AtAsync(database, f.Setup, f.Handling), await AtAsync(database, f.Setup, f.Packing)));
    }
}
