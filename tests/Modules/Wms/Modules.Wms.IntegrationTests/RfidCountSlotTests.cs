using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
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
}
