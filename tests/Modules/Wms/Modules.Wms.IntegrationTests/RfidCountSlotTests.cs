using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidCountTestSupport;
using static Modules.Wms.IntegrationTests.RfidTagTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Resolver por slot las diferencias de un conteo por RFID (tarjeta 976): los <c>Count</c> que deja y el ajuste de un
/// producto no esperado.</summary>
public sealed class RfidCountSlotTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Plan> ArrangeRackAsync(TestDatabase database, QepApiFactory factory) =>
        ArrangePlanAsync(database, factory, withLayout: false);

    /// <summary>Un <c>Count</c> guardado y su única línea.</summary>
    private sealed record CountTask(
        string Number, Guid Location, Guid? LotId, string StockStatus, string Status, string SourceType, Guid SourceId);

    private static async Task<IReadOnlyList<CountTask>> CountTasksAsync(TestDatabase database)
    {
        var rows = await ScalarAsync<string>(
            database,
            """
            SELECT COALESCE(string_agg(concat_ws('|', t.number, l.from_location_id, COALESCE(l.lot_id::text, ''), l.stock_status,
                t.status, t.source_type, t.source_id), ';' ORDER BY t.number), '')
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Count'
            """);
        return
        [
            .. rows.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(row => row.Split('|'))
                .Select(fields => new CountTask(
                    fields[0], Guid.Parse(fields[1]), fields[2].Length == 0 ? null : Guid.Parse(fields[2]), fields[3], fields[4],
                    fields[5], Guid.Parse(fields[6]))),
        ];
    }

    // 12 en RK-1-L1-B1 y 8 en RK-1-L2-B1, con 18 leídas de 20: no se sabe a cuál de los dos slots le faltan dos.
    private static async Task<(Plan Plan, Product Product)> ArrangeSplitAsync(TestDatabase database, QepApiFactory factory)
    {
        var plan = await ArrangeRackAsync(database, factory);
        var product = await StockedAsync(factory, plan, "Cuido", 20, 12m, plan.Bin1A);
        await StockAsync(factory, plan.Setup, plan.Bin2A, 8m, variant: product.Id);
        return (plan, product);
    }

    private static async Task<TaskDto> NextAsync(HttpClient counter, Guid warehouseId) =>
        await Tasks.TaskApiSupport.ReadAsync<TaskDto>(await NextRawAsync(counter, warehouseId));

    private static Task<HttpResponseMessage> CountAsync(HttpClient counter, TaskDto task, decimal counted, Guid? lot = null) =>
        CountRawAsync(
            counter,
            task.Id,
            task.Lines[0].Id,
            CountBody(task.LeaseToken!.Value, task.Lines[0].FromLocationId, counted, lot),
            Guid.NewGuid().ToString());

    private static async Task<AdjustmentPageDto> AdjustmentsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AdjustmentPageDto>($"{WmsUrl()}/adjustments?pageSize=50", Ct))!;

    [Fact]
    public async Task AShortageInTwoSlotsLeavesACountInEachAndNoAdjustment()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);

        var item = Assert.Single(count.Items);
        Assert.Equal(("Differs", null), (item.Status, item.AdjustmentNumber));
        Assert.Equal(2, item.TaskNumbers.Distinct().Count());
        var tasks = await CountTasksAsync(database);
        Assert.Equal(item.TaskNumbers, tasks.Select(task => task.Number));
        Assert.Equal(new[] { plan.Bin1A, plan.Bin2A }.Order(), tasks.Select(task => task.Location).Order());
        var countId = await ScalarAsync<Guid>(database, "SELECT id FROM wms.rfid_counts");
        Assert.All(tasks, task => Assert.Equal(("Ready", "RfidCount", countId), (task.Status, task.SourceType, task.SourceId)));
        Assert.Equal(0L, await CountRowsAsync(database, "adjustments"));
        Assert.Equal(0L, await CountRowsAsync(database, "incidents"));
        Assert.Equal(12m, await OnHandAsync(database, plan.Bin1A, product.Id, StockStatus.Available));
        Assert.Equal(8m, await OnHandAsync(database, plan.Bin2A, product.Id, StockStatus.Available));
    }

    [Theory]
    [InlineData("two lots")]
    [InlineData("two statuses")]
    public async Task LotsAndStatusesGetTheirOwnCount(string shape)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await ProductAsync(factory, plan, "Cuido", 3);
        var key = new StockKey(s.OwnerId, plan.Bin2A, product.Id, null, StockStatus.Available);
        var expected = new List<(Guid? Lot, string Status)>();
        if (shape == "two lots")
        {
            foreach (var code in new[] { "L1", "L2" })
            {
                var lot = await CreateLotAsync(factory, s, product.Id, code);
                await SeedBalanceAsync(database, s, key with { LotId = lot }, 5m);
                expected.Add((lot, "Available"));
            }
        }
        else
        {
            await SeedBalanceAsync(database, s, key, 5m);
            await SeedBalanceAsync(database, s, key with { Status = StockStatus.Blocked }, 5m);
            expected.AddRange([(null, "Available"), (null, "Blocked")]);
        }

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);

        Assert.Equal(2, Assert.Single(count.Items).TaskNumbers.Count);
        var tasks = await CountTasksAsync(database);
        Assert.All(tasks, task => Assert.Equal(plan.Bin2A, task.Location));
        Assert.Equal(expected.Order(), tasks.Select(task => (task.LotId, task.StockStatus)).Order());
    }

    [Fact]
    public async Task ProductsThatDoNotAskForACountLeaveAnEmptyList()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var matching = await StockedAsync(factory, plan, "A cuadra", 4, 3m, plan.Bin1A);
        await StockAsync(factory, s, plan.Bin2A, 1m, variant: matching.Id);
        var serial = await ProductAsync(factory, plan, "B por serie", 3);
        await SetTrackingAsync(s.Manager, serial.Id, "Serial");
        await ReceiveSerialAsync(factory, s, "SN-1", plan.Bin1A, variant: serial.Id);
        await ReceiveSerialAsync(factory, s, "SN-2", plan.Bin2A, variant: serial.Id);
        var untagged = await StockedAsync(factory, plan, "C sin etiquetar", 0, 5m, plan.Bin1A);
        await StockAsync(factory, s, plan.Bin2A, 5m, variant: untagged.Id);

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. matching.Epcs, .. serial.Epcs]);

        Assert.Equal(
            [(matching.Id, "Matches"), (serial.Id, "SerialTracked"), (untagged.Id, "Untagged")],
            count.Items.Select(item => (item.VariantId, item.Status)));
        Assert.All(count.Items, item =>
        {
            Assert.NotNull(item.TaskNumbers);
            Assert.Empty(item.TaskNumbers);
        });
        Assert.Empty(await CountTasksAsync(database));
    }

    [Fact]
    public async Task TheTaskDoesNotSayWhatWasExpected()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var (_, counter) = await SeedCounterAsync(factory);
        using var _c = counter;

        var task = await NextAsync(counter, s.WarehouseId);

        var line = Assert.Single(task.Lines);
        Assert.Equal((0m, 0m), (line.QuantityPlanned, line.QuantityRemaining));
        Assert.Null(task.Note);
        Assert.Null(task.SourceNumber);
    }

    [Fact]
    public async Task CountingTheSlotsProposesTheAdjustmentOfTheOneThatIsShort()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var (_, counter) = await SeedCounterAsync(factory);
        using var _c = counter;

        for (var index = 0; index < 2; index++)
        {
            var task = await NextAsync(counter, s.WarehouseId);
            var response = await CountAsync(counter, task, task.Lines[0].FromLocationId == plan.Bin1A ? 12m : 6m);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        }

        var adjustment = Assert.Single((await AdjustmentsAsync(s.Manager)).Items);
        var line = Assert.Single(adjustment.Lines);
        Assert.Equal((plan.Bin2A, product.Id, -2m), (line.LocationId, line.VariantId, line.QuantityDelta));
    }

    [Fact]
    public async Task ReadingAgainReturnsTheSameOpenCounts()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        string[] epcs = [.. product.Epcs.Take(18)];
        var first = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, epcs);
        var (_, counter) = await SeedCounterAsync(factory);
        using var _c = counter;
        var taken = await NextAsync(counter, s.WarehouseId);
        Assert.Equal("InProgress", taken.Status);

        var again = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, epcs);

        Assert.Equal(Assert.Single(first.Items).TaskNumbers, Assert.Single(again.Items).TaskNumbers);
        Assert.Equal(2, (await CountTasksAsync(database)).Count);
    }

    [Fact]
    public async Task ACountOpenedByAnIncidentIsReused()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        var (_, operatorClient) = await SeedOperatorAsync(factory);
        using var _o = operatorClient;
        using var report = new HttpRequestMessage(HttpMethod.Post, $"{WmsUrl()}/incidents")
        {
            Content = JsonContent.Create(new
            {
                warehouseId = s.WarehouseId,
                type = "LocationMismatch",
                locationId = plan.Bin1A,
                variantId = product.Id,
                note = "No está donde debería",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        report.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var reported = await operatorClient.SendAsync(report, Ct);
        Assert.True(reported.StatusCode == HttpStatusCode.Created, await BodyAsync(reported));
        var opened = Assert.Single(await CountTasksAsync(database));

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);

        var numbers = Assert.Single(count.Items).TaskNumbers;
        Assert.Equal(2, numbers.Count);
        Assert.Contains(opened.Number, numbers);
        var tasks = await CountTasksAsync(database);
        Assert.Equal(["Incident", "RfidCount"], tasks.Select(task => task.SourceType));
    }

    [Fact]
    public async Task AClosedCountIsNotReused()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        string[] epcs = [.. product.Epcs.Take(18)];
        var first = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, epcs);
        var (_, counter) = await SeedCounterAsync(factory);
        using var _c = counter;
        var taken = await NextAsync(counter, s.WarehouseId);
        var counted = await CountAsync(counter, taken, taken.Lines[0].FromLocationId == plan.Bin1A ? 12m : 8m);
        Assert.True(counted.StatusCode == HttpStatusCode.OK, await BodyAsync(counted));

        var again = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, epcs);

        var numbers = Assert.Single(again.Items).TaskNumbers;
        Assert.Equal(2, numbers.Count);
        Assert.DoesNotContain(taken.Number, numbers);
        Assert.Single(numbers.Except(Assert.Single(first.Items).TaskNumbers));
        Assert.Equal(3, (await CountTasksAsync(database)).Count);
    }

    [Fact]
    public async Task TheSameKeyLeavesTheSameTasks()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        var body = SubmitBody(plan.Rack, [.. product.Epcs.Take(18)]);
        var key = Guid.NewGuid().ToString();

        var first = await SubmitRawAsync(s.Manager, s.WarehouseId, body, key);
        var second = await SubmitRawAsync(s.Manager, s.WarehouseId, body, key);

        Assert.True(first.StatusCode == HttpStatusCode.OK, await BodyAsync(first));
        Assert.True(second.StatusCode == HttpStatusCode.OK, await BodyAsync(second));
        // La repetición sale del recibo (jsonb), que no conserva el orden de las propiedades.
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(await BodyAsync(first)), JsonNode.Parse(await BodyAsync(second))));
        Assert.Equal(2, (await CountTasksAsync(database)).Count);
        Assert.Equal(2L, await CountRowsAsync(database, "rfid_count_tasks"));
    }

    // La que manda: el envío espera a quien está abriendo el Count de uno de sus slots y devuelve ese mismo.
    [Fact]
    public async Task ACountWaitsForWhoeverIsOpeningTheSameSlot()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var recorder = scope.ServiceProvider.GetRequiredService<TaskIncidentRecorder>();
        var target = await recorder.LockCountTargetAsync(
            s.TenantId, s.WarehouseId, s.OwnerId, plan.Bin1A, product.Id, null, StockStatus.Available, Ct);

        var submit = SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [.. product.Epcs.Take(18)]));
        // El envío queda en cola detrás del count-key que este scope tiene en su conexión.
        var holder = (NpgsqlConnection)scope.ServiceProvider.GetRequiredService<WmsDbContext>().Database.GetDbConnection();
        await AdvisoryLockQueue.WaitBehindAsync(holder, submit, TimeSpan.FromSeconds(30));
        var opened = await recorder.OpenCountsAsync(
            s.TenantId, [target!], TaskSourceType.Manual, Guid.CreateVersion7(), DateOnly.FromDateTime(DateTime.UtcNow),
            DateTimeOffset.UtcNow, Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        var response = await submit;

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var item = Assert.Single((await Tasks.TaskApiSupport.ReadAsync<RfidCountDto>(response)).Items);
        Assert.Contains(Assert.Single(opened).Number, item.TaskNumbers);
        Assert.Equal(2, (await CountTasksAsync(database)).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoSimultaneousCountsLeaveTheSameTasks(bool sameKey)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        var body = SubmitBody(plan.Rack, [.. product.Epcs.Take(18)]);
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(
            SubmitRawAsync(s.Manager, s.WarehouseId, body, key),
            SubmitRawAsync(s.Manager, s.WarehouseId, body, sameKey ? key : Guid.NewGuid().ToString()));

        var numbers = new List<IReadOnlyList<string>>();
        foreach (var response in responses)
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
            numbers.Add(Assert.Single((await Tasks.TaskApiSupport.ReadAsync<RfidCountDto>(response)).Items).TaskNumbers);
        }

        Assert.Equal(2, numbers[0].Count);
        Assert.Equal(numbers[0], numbers[1]);
        Assert.Equal(2, (await CountTasksAsync(database)).Count);
    }

    // DA-17 y DA-47: quien leyó la estantería provocó la diferencia que el Count encontró, aunque la haya contado otra persona.
    [Fact]
    public async Task WhoeverCountedByRfidCannotApproveWhatTheSlotCountFound()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        string[] rfid =
            [WmsPermissions.DocumentRead, WmsPermissions.CountPerform, WmsPermissions.AdjustmentApprove];
        var (_, first) = await SeedMemberAsync(factory, "01900000-0000-7000-8000-000000000031", rfid);
        var (_, second) = await SeedMemberAsync(factory, "01900000-0000-7000-8000-000000000032", rfid);
        var (_, counter) = await SeedCounterAsync(factory);
        var (_, approver) = await SeedMemberAsync(
            factory,
            "01900000-0000-7000-8000-000000000033",
            WmsPermissions.DocumentRead,
            WmsPermissions.AdjustmentApprove);
        using var _a = first;
        using var _b = second;
        using var _c = counter;
        using var _d = approver;
        string[] epcs = [.. product.Epcs.Take(18)];
        var sent = await SubmitAsync(first, s.WarehouseId, plan.Rack, epcs);
        var reused = await SubmitAsync(second, s.WarehouseId, plan.Rack, epcs);
        Assert.Equal(Assert.Single(sent.Items).TaskNumbers, Assert.Single(reused.Items).TaskNumbers);

        // Quien contó por RFID sí puede contar un slot; el que falta lo cuenta otra persona.
        var own = await NextAsync(first, s.WarehouseId);
        var counted = await CountAsync(first, own, own.Lines[0].FromLocationId == plan.Bin1A ? 12m : 8m);
        Assert.True(counted.StatusCode == HttpStatusCode.OK, await BodyAsync(counted));
        var other = await NextAsync(counter, s.WarehouseId);
        var shorted = await CountAsync(counter, other, other.Lines[0].FromLocationId == plan.Bin1A ? 10m : 6m);
        Assert.True(shorted.StatusCode == HttpStatusCode.OK, await BodyAsync(shorted));
        var adjustment = Assert.Single((await AdjustmentsAsync(s.Manager)).Items);

        foreach (var involved in new[] { first, second })
        {
            var denied = await AdjustmentTestSupport.ActionRawAsync(
                involved, adjustment.Id, "approve", new { version = adjustment.Version });
            Assert.True(denied.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(denied));
            Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(denied));
        }

        var approved = await AdjustmentTestSupport.ActionRawAsync(
            approver, adjustment.Id, "approve", new { version = adjustment.Version });
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await BodyAsync(approved));
    }

    // 2 leídas de un producto que el sistema no tiene en la estantería.
    private static async Task<(Plan Plan, Product Product)> ArrangeUnexpectedAsync(TestDatabase database, QepApiFactory factory)
    {
        var plan = await ArrangeRackAsync(database, factory);
        return (plan, await ProductAsync(factory, plan, "No esperado", 2));
    }

    private static async Task AssertNothingCreatedAsync(TestDatabase database)
    {
        Assert.Equal(0L, await CountRowsAsync(database, "adjustments"));
        Assert.Equal(0L, await CountRowsAsync(database, "incidents"));
        Assert.Empty(await CountTasksAsync(database));
    }

    private static async Task<HttpClient> ApproverAsync(QepApiFactory factory) =>
        (await SeedMemberAsync(
            factory,
            "01900000-0000-7000-8000-000000000034",
            WmsPermissions.DocumentRead,
            WmsPermissions.AdjustmentApprove)).Client;

    [Fact]
    public async Task AnUnexpectedProductWithItsSlotProposesItsEntry()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;

        var count = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);

        var item = Assert.Single(count.Items);
        Assert.Equal("Unexpected", item.Status);
        Assert.Empty(item.TaskNumbers);
        var adjustment = Assert.Single((await AdjustmentsAsync(s.Manager)).Items);
        Assert.Equal((item.AdjustmentNumber, s.OwnerId), (adjustment.Number, adjustment.OwnerId));
        var line = Assert.Single(adjustment.Lines);
        Assert.Equal(
            (plan.Bin1A, product.Id, 2m, "Available", (Guid?)null),
            (line.LocationId, line.VariantId, line.QuantityDelta, line.Status, line.LotId));
        Assert.Equal(0m, await ScalarAsync<decimal>(database, "SELECT expected_qty FROM wms.incidents"));

        using var approver = await ApproverAsync(factory);
        var approved = await AdjustmentTestSupport.ActionRawAsync(
            approver, adjustment.Id, "approve", new { version = adjustment.Version });
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await BodyAsync(approved));
        var posted = await AdjustmentTestSupport.PostRawAsync(
            approver, adjustment.Id, (await Tasks.TaskApiSupport.ReadAsync<AdjustmentDto>(approved)).Version);
        Assert.True(posted.StatusCode == HttpStatusCode.OK, await BodyAsync(posted));
        Assert.Equal(2m, await OnHandAsync(database, plan.Bin1A, product.Id, StockStatus.Available));
    }

    [Fact]
    public async Task WithoutItsSlotNothingChanges()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);

        var item = Assert.Single(count.Items);
        Assert.Equal(("Unexpected", null), (item.Status, item.AdjustmentNumber));
        Assert.Empty(item.TaskNumbers);
        await AssertNothingCreatedAsync(database);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(0, null)]
    public async Task TheTypedQuantityOfAnUnexpectedProductIsTheOneProposed(int typed, int? proposed)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;

        await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, [(product.Id, typed)], [(product.Id, plan.Bin1A)]);

        if (proposed is null)
        {
            await AssertNothingCreatedAsync(database);
        }
        else
        {
            var line = Assert.Single(Assert.Single((await AdjustmentsAsync(s.Manager)).Items).Lines);
            Assert.Equal((decimal)proposed.Value, line.QuantityDelta);
        }
    }

    [Fact]
    public async Task ALotTrackedUnexpectedProductAsksForACountOfItsSlot()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;
        await SetTrackingAsync(s.Manager, product.Id, "Lot");
        var lot = await CreateLotAsync(factory, s, product.Id, "L1");

        var count = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);

        var item = Assert.Single(count.Items);
        Assert.Null(item.AdjustmentNumber);
        Assert.Equal(Assert.Single(await CountTasksAsync(database)).Number, Assert.Single(item.TaskNumbers));
        Assert.Equal(0L, await CountRowsAsync(database, "adjustments"));
        var (_, counter) = await SeedCounterAsync(factory);
        using var _c = counter;
        var task = await NextAsync(counter, s.WarehouseId);
        var counted = await CountAsync(counter, task, 2m, lot);
        Assert.True(counted.StatusCode == HttpStatusCode.OK, await BodyAsync(counted));
        var line = Assert.Single(Assert.Single((await AdjustmentsAsync(s.Manager)).Items).Lines);
        Assert.Equal((plan.Bin1A, 2m, (Guid?)lot), (line.LocationId, line.QuantityDelta, line.LotId));
    }

    // El Count que deja el envío para un producto por lote no esperado, ya en manos de quien lo cuenta.
    private static async Task<HttpClient> CountingTheUnexpectedLotAsync(TestDatabase database, QepApiFactory factory)
    {
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;
        await SetTrackingAsync(s.Manager, product.Id, "Lot");
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);
        return (await SeedCounterAsync(factory)).Client;
    }

    [Fact]
    public async Task AnEmptySlotOfALotTrackedUnexpectedProductClosesInZeroWithoutLot()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        using var counter = await CountingTheUnexpectedLotAsync(database, factory);
        var task = await NextAsync(counter, await ScalarAsync<Guid>(database, "SELECT warehouse_id FROM wms.rfid_counts"));

        var response = await CountAsync(counter, task, 0m);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var closed = await Tasks.TaskApiSupport.ReadAsync<TaskDto>(response);
        Assert.Equal(("Done", null), (closed.Status, Assert.Single(closed.Lines).LotId));
        Assert.Equal(0L, await CountRowsAsync(database, "adjustments"));
        Assert.Equal(0L, await CountRowsAsync(database, "incidents"));
    }

    [Fact]
    public async Task WithoutLotOnlyZeroIsAccepted()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        using var counter = await CountingTheUnexpectedLotAsync(database, factory);
        var task = await NextAsync(counter, await ScalarAsync<Guid>(database, "SELECT warehouse_id FROM wms.rfid_counts"));

        var response = await CountAsync(counter, task, 2m);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.lot.required", await CodeOfAsync(response));
        Assert.Equal("InProgress", Assert.Single(await CountTasksAsync(database)).Status);
    }

    [Fact]
    public async Task ASlotForAProductThatIsNotUnexpectedHasNoEffect()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var matching = await StockedAsync(factory, plan, "A cuadra", 1, 1m, plan.Bin1A);
        var serial = await ProductAsync(factory, plan, "B por serie", 1);
        await SetTrackingAsync(s.Manager, serial.Id, "Serial");
        var unread = await ProductAsync(factory, plan, "C sin leer", 1);

        var count = await SubmitAsync(
            s.Manager,
            s.WarehouseId,
            plan.Rack,
            [.. matching.Epcs, .. serial.Epcs],
            placements: [(matching.Id, plan.Bin2A), (serial.Id, plan.Bin2A), (unread.Id, plan.Bin2A)]);

        Assert.Equal(
            [(matching.Id, "Matches"), (serial.Id, "SerialTracked")],
            count.Items.Select(item => (item.VariantId, item.Status)));
        await AssertNothingCreatedAsync(database);
    }

    [Fact]
    public async Task ReadingAgainTheSameUnexpectedProductReusesItsAdjustment()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;

        var first = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);
        var again = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);

        var number = Assert.Single(first.Items).AdjustmentNumber;
        Assert.NotNull(number);
        Assert.Equal(number, Assert.Single(again.Items).AdjustmentNumber);
        Assert.Equal(1L, await CountRowsAsync(database, "adjustments"));
    }

    [Fact]
    public async Task IfTheSlotReceivedStockTheEntryIsRejected()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);
        var adjustment = Assert.Single((await AdjustmentsAsync(s.Manager)).Items);
        await StockAsync(factory, s, plan.Bin1A, 1m, variant: product.Id);
        using var approver = await ApproverAsync(factory);

        var response = await AdjustmentTestSupport.ActionRawAsync(
            approver, adjustment.Id, "approve", new { version = adjustment.Version });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(response));
        var task = Assert.Single(await CountTasksAsync(database));
        Assert.Equal((plan.Bin1A, "Ready"), (task.Location, task.Status));
    }

    [Fact]
    public async Task ABlockedSlotIsAccepted()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", plan.Bin1A));

        var count = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);

        Assert.NotNull(Assert.Single(count.Items).AdjustmentNumber);
    }

    /// <summary>La entrada de un no esperado propuesta en dos slots: cada envío lo puso en uno.</summary>
    private sealed record TwoEntries(Plan Plan, Product Product, AdjustmentDto First, AdjustmentDto Second);

    // 3 físicas de un producto sin existencias: se envía con un slot y después con otro.
    private static async Task<TwoEntries> ArrangeTwoEntriesAsync(TestDatabase database, QepApiFactory factory)
    {
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await ProductAsync(factory, plan, "No esperado", 3);
        var first = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);
        var second = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin2A)]);
        var adjustments = (await AdjustmentsAsync(s.Manager)).Items;
        Assert.Equal(2, adjustments.Count);
        return new TwoEntries(
            plan,
            product,
            adjustments.Single(item => item.Number == Assert.Single(first.Items).AdjustmentNumber),
            adjustments.Single(item => item.Number == Assert.Single(second.Items).AdjustmentNumber));
    }

    private static Task<HttpResponseMessage> ApproveRawAsync(HttpClient approver, AdjustmentDto adjustment) =>
        AdjustmentTestSupport.ActionRawAsync(approver, adjustment.Id, "approve", new { version = adjustment.Version });

    private static async Task<AdjustmentDto> ApproveAsync(HttpClient approver, AdjustmentDto adjustment)
    {
        var response = await ApproveRawAsync(approver, adjustment);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await Tasks.TaskApiSupport.ReadAsync<AdjustmentDto>(response);
    }

    private static async Task PostAsync(HttpClient approver, AdjustmentDto adjustment)
    {
        var response = await AdjustmentTestSupport.PostRawAsync(approver, adjustment.Id, adjustment.Version);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    // Lo mismo que cualquier ajuste de conteo viejo, sin decir cantidades.
    private static async Task AssertStaleAsync(TestDatabase database, HttpResponseMessage response, Guid adjustmentId)
    {
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, body);
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(response));
        Assert.DoesNotContain("había", body, StringComparison.Ordinal);
        Assert.Equal(
            "Rejected",
            await ScalarAsync<string>(database, "SELECT status FROM wms.adjustments WHERE id = @id", ("id", adjustmentId)));
    }

    private static Task<decimal> OnHandOfAsync(TestDatabase database, Guid variantId) =>
        ScalarAsync<decimal>(
            database,
            """
            SELECT COALESCE(sum(b.on_hand), 0) FROM wms.stock_balances b
            JOIN wms.locations l ON l.id = b.location_id
            WHERE b.variant_id = @variant AND l.kind = 'Bin'
            """,
            ("variant", variantId));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyOneOfTwoEntriesOfTheSameUnexpectedProductIsPosted(bool bothApprovedBeforePosting)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product, first, second) = await ArrangeTwoEntriesAsync(database, factory);
        using var approver = await ApproverAsync(factory);
        var approvedFirst = await ApproveAsync(approver, first);
        var approvedSecond = bothApprovedBeforePosting ? await ApproveAsync(approver, second) : null;
        await PostAsync(approver, approvedFirst);

        var response = approvedSecond is null
            ? await ApproveRawAsync(approver, second)
            : await AdjustmentTestSupport.PostRawAsync(approver, second.Id, approvedSecond.Version);

        await AssertStaleAsync(database, response, second.Id);
        Assert.Equal(3m, await OnHandOfAsync(database, product.Id));
        // El recuento es del slot del ajuste viejo.
        Assert.Equal(plan.Bin2A, Assert.Single(await CountTasksAsync(database)).Location);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEntryIsStaleOnceTheProductShowsUpInAnotherSlotOfTheRack(bool approvedBeforeTheMovement)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);
        var adjustment = Assert.Single((await AdjustmentsAsync(s.Manager)).Items);
        using var approver = await ApproverAsync(factory);
        var approved = approvedBeforeTheMovement ? await ApproveAsync(approver, adjustment) : null;
        await StockAsync(factory, s, plan.Bin2A, 2m, variant: product.Id);

        var response = approved is null
            ? await ApproveRawAsync(approver, adjustment)
            : await AdjustmentTestSupport.PostRawAsync(approver, adjustment.Id, approved.Version);

        await AssertStaleAsync(database, response, adjustment.Id);
        Assert.Equal(2m, await OnHandOfAsync(database, product.Id));
    }

    // Cada uno bloquea los saldos de su clave: sin un candado de la estantería ninguno vería al otro.
    [Fact]
    public async Task TwoEntriesPostedAtOnceLeaveOne()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product, first, second) = await ArrangeTwoEntriesAsync(database, factory);
        using var approver = await ApproverAsync(factory);
        var approvedFirst = await ApproveAsync(approver, first);
        var approvedSecond = await ApproveAsync(approver, second);

        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@space, hashtext(@key))", holder, hold))
        {
            take.Parameters.AddWithValue("space", AdvisoryLockNamespaces.Wms);
            take.Parameters.AddWithValue("key", RfidCountLock.KeyFor(plan.Setup.TenantId, plan.Rack));
            await take.ExecuteNonQueryAsync(Ct);
        }

        var posts = Task.WhenAll(
            AdjustmentTestSupport.PostRawAsync(approver, first.Id, approvedFirst.Version),
            AdjustmentTestSupport.PostRawAsync(approver, second.Id, approvedSecond.Version));
        await AdvisoryLockQueue.WaitBehindAsync(holder, posts, TimeSpan.FromSeconds(15), 2);
        await hold.RollbackAsync(Ct);
        var responses = await posts;

        var rejected = Assert.Single(responses, response => response.StatusCode != HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(rejected));
        Assert.Equal(3m, await OnHandOfAsync(database, product.Id));
    }

    // Un movimiento común no toma el candado de la estantería: sin el del producto confirmaría entre la última comprobación y el asiento.
    [Fact]
    public async Task AMovementInFlightIsSeenBeforePostingTheEntry()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeUnexpectedAsync(database, factory);
        var s = plan.Setup;
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs, placements: [(product.Id, plan.Bin1A)]);
        using var approver = await ApproverAsync(factory);
        var approved = await ApproveAsync(approver, Assert.Single((await AdjustmentsAsync(s.Manager)).Items));

        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<IInventoryLedger>().PostAsync(
            Batch(s, Entry(
                s, s.Supplier, StockStatus.Available, plan.Bin2A, StockStatus.Available, 2m, variant: product.Id)),
            Ct);
        var holder = (NpgsqlConnection)scope.ServiceProvider.GetRequiredService<WmsDbContext>().Database.GetDbConnection();

        var posting = AdjustmentTestSupport.PostRawAsync(approver, approved.Id, approved.Version);
        await AdvisoryLockQueue.WaitBehindAsync(holder, posting, TimeSpan.FromSeconds(30));
        await unitOfWork.SaveChangesAsync(Ct);
        var response = await posting;

        Assert.True(response.StatusCode == HttpStatusCode.PreconditionFailed, await BodyAsync(response));
        Assert.Equal("concurrency.conflict", await CodeOfAsync(response));
        await AssertStaleAsync(
            database, await AdjustmentTestSupport.PostRawAsync(approver, approved.Id, approved.Version), approved.Id);
        Assert.Equal(2m, await OnHandOfAsync(database, product.Id));
        Assert.Equal(2m, await OnHandAsync(database, plan.Bin2A, product.Id, StockStatus.Available));
        Assert.Equal(plan.Bin1A, Assert.Single(await CountTasksAsync(database)).Location);
    }

    // Sólo la entrada de un no esperado exige el producto quieto: los demás ajustes conviven con sus movimientos.
    [Fact]
    public async Task AShortageIsPostedWithoutWaitingForItsProduct()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin1A);
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        using var approver = await ApproverAsync(factory);
        var approved = await ApproveAsync(approver, Assert.Single((await AdjustmentsAsync(s.Manager)).Items));
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        await QueryAsync<object>(
            holder,
            "SELECT pg_advisory_xact_lock_shared(@space, hashtext(@key))",
            ("space", AdvisoryLockNamespaces.Wms),
            ("key", StockVariantLock.KeyFor(s.TenantId, product.Id)));

        var response = await AdjustmentTestSupport.PostRawAsync(approver, approved.Id, approved.Version)
            .WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    // Un ajuste que esperaba existencias sólo mira su clave, como siempre.
    [Fact]
    public async Task AShortageIsPostedEvenIfTheProductShowsUpInAnotherSlot()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin1A);
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var adjustment = Assert.Single((await AdjustmentsAsync(s.Manager)).Items);
        await StockAsync(factory, s, plan.Bin2A, 5m, variant: product.Id);
        using var approver = await ApproverAsync(factory);

        await PostAsync(approver, await ApproveAsync(approver, adjustment));

        Assert.Equal(18m, await OnHandAsync(database, plan.Bin1A, product.Id, StockStatus.Available));
    }

    // 201 lotes en un slot piden 201 Count: cada envío crea a lo sumo 200.
    [Fact]
    public async Task ASubmitCreatesAtMostTwoHundredCounts()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await ProductAsync(factory, plan, "Cuido", 1);
        var key = new StockKey(s.OwnerId, plan.Bin1A, product.Id, null, StockStatus.Available);
        foreach (var number in Enumerable.Range(1, 201))
        {
            var lot = await CreateLotAsync(factory, s, product.Id, $"L{number:D3}");
            await SeedBalanceAsync(database, s, key with { LotId = lot }, 1m);
        }

        var first = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);
        var tasksAfterTheFirst = (await CountTasksAsync(database)).Count;
        var second = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);

        Assert.Equal(("Differs", 200), (Assert.Single(first.Items).Status, Assert.Single(first.Items).TaskNumbers.Count));
        Assert.Equal(200, tasksAfterTheFirst);
        Assert.Equal(201, Assert.Single(second.Items).TaskNumbers.Count);
        Assert.Equal(201, (await CountTasksAsync(database)).Count);
    }

    // Un producto con 250 saldos en RK-1-L1-B1, uno por lote: leída una etiqueta, los 250 piden su propio Count.
    private static async Task<(Plan Plan, Product Product)> ArrangeManyLotsAsync(TestDatabase database, QepApiFactory factory)
    {
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await ProductAsync(factory, plan, "Cuido", 1);
        var key = new StockKey(s.OwnerId, plan.Bin1A, product.Id, null, StockStatus.Available);
        foreach (var number in Enumerable.Range(1, 250))
        {
            var lot = await CreateLotAsync(factory, s, product.Id, $"L{number:D3}");
            await SeedBalanceAsync(database, s, key with { LotId = lot }, 1m);
        }

        return (plan, product);
    }

    // Con las primeras 200 ya cerradas y sin ajuste aprobado, los 250 siguen sin cuadrar.
    [Fact]
    public async Task SuccessiveCountsAskForEverySlotEvenIfTheFirstOnesClosed()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeManyLotsAsync(database, factory);
        var s = plan.Setup;

        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);
        await ExecuteAsync(
            database,
            """
            UPDATE wms.task_lines SET line_status = 'Done', quantity_counted = 1
            WHERE task_id IN (SELECT id FROM wms.tasks WHERE type = 'Count');
            UPDATE wms.tasks SET status = 'Done', completed_at = now() WHERE type = 'Count'
            """);
        var second = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);

        Assert.Equal(200, Assert.Single(second.Items).TaskNumbers.Count);
        Assert.Equal(250, (await CountTasksAsync(database)).Select(task => task.LotId).Distinct().Count());
    }

    private static async Task<T> QueryAsync<T>(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    // El envío queda detenido justo antes de numerar sus tareas, con todos sus candados de conteo puestos.
    [Fact]
    public async Task ASubmitLocksOnlyWhatItCanAskFor()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeManyLotsAsync(database, factory);
        var s = plan.Setup;
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        await QueryAsync<object>(
            holder,
            "SELECT pg_advisory_xact_lock(@space, hashtext(@key))",
            ("space", AdvisoryLockNamespaces.Wms),
            ("key", $"task-seq:{s.TenantId:D}"));

        var submit = SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, product.Epcs));
        await AdvisoryLockQueue.WaitBehindAsync(holder, submit, TimeSpan.FromSeconds(60));
        var locks = await QueryAsync<long>(
            holder,
            """
            SELECT count(*) FROM pg_locks
             WHERE locktype = 'advisory' AND granted AND pid = (
                SELECT waiting.pid FROM pg_locks waiting
                  JOIN pg_locks held USING (locktype, database, classid, objid, objsubid)
                 WHERE held.locktype = 'advisory' AND held.pid = pg_backend_pid() AND held.granted AND NOT waiting.granted)
            """);
        await hold.RollbackAsync(Ct);
        var response = await submit;

        Assert.InRange(locks, 201L, 205L);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    // Quien cierra un Count tiene su fila y después numera su ajuste: si el envío numerara antes de pedirla, se trabarían.
    [Fact]
    public async Task TheOpenCountsAreLockedBeforeNumbering()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, split) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. split.Epcs.Take(18)]);
        var shortage = await StockedAsync(factory, plan, "Otro", 20, 20m, plan.Bin1A);
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        await QueryAsync<Guid>(holder, "SELECT id FROM wms.tasks WHERE type = 'Count' ORDER BY id LIMIT 1 FOR UPDATE");

        var submit = SubmitRawAsync(
            s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [.. split.Epcs.Take(18), .. shortage.Epcs.Take(18)]));
        await WaitForTheRowAsync(database, holder, submit);

        var numbering = await QueryAsync<bool>(
            holder,
            "SELECT pg_try_advisory_xact_lock(@space, hashtext(@key))",
            ("space", AdvisoryLockNamespaces.Wms),
            ("key", $"adj-seq:{s.TenantId:D}"));
        await hold.CommitAsync(Ct);
        var response = await submit;

        Assert.True(numbering, "The request numbered an adjustment before locking the open count.");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    // Su count-key no se tomó: con la fila ya en la mano no se puede pedir, así que la clave queda para el envío siguiente.
    [Fact]
    public async Task ACountThatClosedWhileTheSubmitWaitedForItIsAskedAgainByTheNextOne()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, split) = await ArrangeSplitAsync(database, factory);
        var s = plan.Setup;
        string[] epcs = [.. split.Epcs.Take(18)];
        var first = Assert.Single((await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, epcs)).Items).TaskNumbers;
        await using var holder = new NpgsqlConnection(database.GetConnectionString());
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        var held = await QueryAsync<Guid>(holder, "SELECT id FROM wms.tasks WHERE type = 'Count' ORDER BY id LIMIT 1 FOR UPDATE");
        var closed = await QueryAsync<string>(holder, "SELECT number FROM wms.tasks WHERE id = @id", ("id", held));

        var submit = SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, epcs));
        await WaitForTheRowAsync(database, holder, submit);
        await QueryAsync<long>(
            holder,
            """
            WITH lines AS (
                UPDATE wms.task_lines SET line_status = 'Done', quantity_counted = 1 WHERE task_id = @id RETURNING 1),
            closed AS (
                UPDATE wms.tasks SET status = 'Done', completed_at = now() WHERE id = @id RETURNING 1)
            SELECT count(*) FROM lines, closed
            """,
            ("id", held));
        await hold.CommitAsync(Ct);
        var response = await submit;

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var waited = Assert.Single((await Tasks.TaskApiSupport.ReadAsync<RfidCountDto>(response)).Items).TaskNumbers;
        Assert.Equal(first.Except([closed]), waited);
        var next = Assert.Single((await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, epcs)).Items).TaskNumbers;
        Assert.Equal(2, next.Count);
        Assert.DoesNotContain(closed, next);
        Assert.Equal(3, (await CountTasksAsync(database)).Count);
    }

    // Hasta que la petición espera una fila que holder tiene bloqueada.
    private static async Task WaitForTheRowAsync(TestDatabase database, NpgsqlConnection holder, Task request)
    {
        await using var observer = new NpgsqlConnection(database.GetConnectionString());
        await observer.OpenAsync(Ct);
        var clock = Stopwatch.StartNew();
        while (await QueryAsync<long>(
            observer,
            "SELECT count(*) FROM pg_stat_activity WHERE @holder = ANY(pg_blocking_pids(pid))",
            ("holder", holder.ProcessID)) == 0)
        {
            Assert.False(request.IsCompleted, "The request finished without waiting for the open count.");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The request never waited for the open count.");
            await Task.Delay(50, Ct);
        }
    }
}
