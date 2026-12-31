using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.IntegrationTests.Incidents;
using Npgsql;
using static Modules.Wms.IntegrationTests.AdjustmentTestSupport;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidCountTestSupport;
using static Modules.Wms.IntegrationTests.RfidTagTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Los ajustes que propone un conteo por RFID (tarjeta 974).</summary>
public sealed class RfidCountAdjustmentTests
{
    private const string ApproverSubject = "01900000-0000-7000-8000-000000000006";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Plan> ArrangeRackAsync(TestDatabase database, QepApiFactory factory) =>
        ArrangePlanAsync(database, factory, withLayout: false);

    private static async Task<AdjustmentDto> GetAdjustmentAsync(HttpClient client, string number)
    {
        var page = await client.GetFromJsonAsync<AdjustmentPageDto>($"{WmsUrl()}/adjustments?pageSize=50", Ct);
        return page!.Items.Single(item => item.Number == number);
    }

    private static Task<HttpClient> MemberAsync(QepApiFactory factory, string subject, params string[] permissions) =>
        Tasks.TaskApiSupport.SeedMemberAsync(factory, subject, permissions).ContinueWith(task => task.Result.Client, TaskScheduler.Default);

    private static Task<HttpClient> ApproverAsync(QepApiFactory factory, string subject = ApproverSubject) =>
        MemberAsync(factory, subject, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);

    // Un conteo propone varios ajustes en una transacción: pedir los números de uno en uno sin guardar repetiría el mismo.
    [Fact]
    public async Task SeveralNumbersInOneTransactionAreConsecutive()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var saved = (await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, 3m)]))).Number;
        var date = saved.Split('-')[1];
        var day = DateOnly.ParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture);
        await IncidentTestSupport.NumberAndSaveAsync(
            factory, s, number => IncidentTestSupport.NewIncident(s, number), day);

        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);

        var adjustments = await scope.ServiceProvider.GetRequiredService<IAdjustmentRepository>()
            .NextNumbersAsync(s.TenantId, day, 3, Ct);
        var incidents = await scope.ServiceProvider.GetRequiredService<IIncidentRepository>()
            .NextNumbersAsync(s.TenantId, day, 3, Ct);

        Assert.Equal([$"ADJ-{date}-0002", $"ADJ-{date}-0003", $"ADJ-{date}-0004"], adjustments);
        Assert.Equal([$"NOV-{date}-0002", $"NOV-{date}-0003", $"NOV-{date}-0004"], incidents);
    }

    [Fact]
    public async Task AShortageInOneSlotProposesAnAdjustmentAndMovesNothing()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        var movements = await CountRowsAsync(database, "stock_movements");

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);

        var item = Assert.Single(count.Items);
        Assert.Equal("Differs", item.Status);
        var adjustment = await GetAdjustmentAsync(s.Manager, item.AdjustmentNumber!);
        Assert.Equal(("Proposed", "CountVariance"), (adjustment.Status, adjustment.Reason));
        var line = Assert.Single(adjustment.Lines);
        Assert.Equal((plan.Bin2A, product.Id, -2m, "Available"), (line.LocationId, line.VariantId, line.QuantityDelta, line.Status));
        Assert.Equal(20m, await OnHandAsync(database, plan.Bin2A, product.Id, StockStatus.Available));
        Assert.Equal(movements, await CountRowsAsync(database, "stock_movements"));
    }

    [Fact]
    public async Task TheProductsOfOneCountGetTheirOwnAdjustments()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var shortage = await StockedAsync(factory, plan, "A falta", 4, 4m, plan.Bin1A);
        var surplus = await StockedAsync(factory, plan, "B sobra", 5, 3m, plan.Bin2A);
        var matching = await StockedAsync(factory, plan, "C cuadra", 2, 2m, plan.Bin1B);

        var count = await SubmitAsync(
            s.Manager, s.WarehouseId, plan.Rack, [.. shortage.Epcs.Take(3), .. surplus.Epcs, .. matching.Epcs]);

        Assert.Equal([shortage.Id, surplus.Id, matching.Id], count.Items.Select(item => item.VariantId));
        var (first, second) = (count.Items[0].AdjustmentNumber!, count.Items[1].AdjustmentNumber!);
        Assert.Null(count.Items[2].AdjustmentNumber);
        Assert.Equal(int.Parse(first[^4..], CultureInfo.InvariantCulture) + 1, int.Parse(second[^4..], CultureInfo.InvariantCulture));
        Assert.Equal(-1m, Assert.Single((await GetAdjustmentAsync(s.Manager, first)).Lines).QuantityDelta);
        Assert.Equal(2m, Assert.Single((await GetAdjustmentAsync(s.Manager, second)).Lines).QuantityDelta);
        Assert.Equal(2L, await CountRowsAsync(database, "incidents"));
        Assert.Equal(1L, await CountRowsAsync(database, "rfid_counts"));
        Assert.Equal(3L, await CountRowsAsync(database, "rfid_count_lines"));
    }

    [Theory]
    [InlineData("two slots")]
    [InlineData("two lots")]
    [InlineData("two statuses")]
    [InlineData("a handling unit")]
    public async Task SeveralSlotsLotsOrStatusesAreOnlyReported(string shape)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await ProductAsync(factory, plan, "Cuido", 3);
        var key = new StockKey(s.OwnerId, plan.Bin2A, product.Id, null, StockStatus.Available);
        switch (shape)
        {
            case "two slots":
                await SeedBalanceAsync(database, s, key, 5m);
                await SeedBalanceAsync(database, s, key with { LocationId = plan.Bin1A }, 5m);
                break;
            case "two lots":
                await SeedBalanceAsync(database, s, key with { LotId = await CreateLotAsync(factory, s, product.Id, "L1") }, 5m);
                await SeedBalanceAsync(database, s, key with { LotId = await CreateLotAsync(factory, s, product.Id, "L2") }, 5m);
                break;
            case "two statuses":
                await SeedBalanceAsync(database, s, key, 5m);
                await SeedBalanceAsync(database, s, key with { Status = StockStatus.Blocked }, 5m);
                break;
            default:
                var unit = await SeedHandlingUnitAsync(database, s, plan.Bin2A);
                await SeedBalanceAsync(database, s, key with { HandlingUnitId = unit }, 5m);
                break;
        }

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);

        var item = Assert.Single(count.Items);
        Assert.Equal(("Differs", null), (item.Status, item.AdjustmentNumber));
        Assert.Equal(0L, await CountRowsAsync(database, "adjustments"));
    }

    [Fact]
    public async Task SerialUnexpectedAndUntaggedProductsProposeNothing()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var serial = await ProductAsync(factory, plan, "A serie", 2);
        await SetTrackingAsync(s.Manager, serial.Id, "Serial");
        await ReceiveSerialAsync(factory, s, "SN-1", plan.Bin2A, variant: serial.Id);
        var unexpected = await ProductAsync(factory, plan, "B no esperado", 1);
        var untagged = await StockedAsync(factory, plan, "C sin etiquetar", 0, 5m, plan.Bin1A);

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. serial.Epcs, .. unexpected.Epcs]);

        Assert.Equal(
            [(serial.Id, "SerialTracked"), (unexpected.Id, "Unexpected"), (untagged.Id, "Untagged")],
            count.Items.Select(item => (item.VariantId, item.Status)));
        Assert.All(count.Items, item => Assert.Null(item.AdjustmentNumber));
        Assert.Equal(0L, await CountRowsAsync(database, "adjustments"));
    }

    [Fact]
    public async Task ATypedQuantityOfAnUntaggedProductProposes()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Sin etiquetas", 0, 5m, plan.Bin1A);

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [], [(product.Id, 4m)]);

        var item = Assert.Single(count.Items);
        Assert.Equal(("Differs", 0), (item.Status, item.TagsRead));
        Assert.Equal(-1m, Assert.Single((await GetAdjustmentAsync(s.Manager, item.AdjustmentNumber!)).Lines).QuantityDelta);
    }

    [Fact]
    public async Task ATaggedProductWithNothingReadProposesTheWholeShortage()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, []);

        var number = Assert.Single(count.Items).AdjustmentNumber!;
        Assert.Equal(-20m, Assert.Single((await GetAdjustmentAsync(s.Manager, number)).Lines).QuantityDelta);
    }

    [Fact]
    public async Task TheCountKeepsWhoWhereWhenAndItsResult()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        var occurredAt = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-5));

        var response = await SubmitRawAsync(
            s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [.. product.Epcs.Take(18), .. NewEpcs(1)], occurredAt: occurredAt));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var adjustmentId = await ScalarAsync<Guid>(database, "SELECT id FROM wms.adjustments");
        var countId = await ScalarAsync<Guid>(database, "SELECT id FROM wms.rfid_counts");
        Assert.Equal(
            $"{s.MemberId}|{plan.Rack}|true|c72-01|1|{product.Id}|18|true|20.000000|Differs|{adjustmentId}",
            await ScalarAsync<string>(
                database,
                """
                SELECT concat_ws('|', c.counted_by, c.rack_id, (c.occurred_at = @occurred)::text, c.device_id, c.unknown_tags,
                    l.variant_id, l.tags_read, (l.manual_qty IS NULL)::text, l.expected_qty, l.status, l.adjustment_id)
                FROM wms.rfid_counts c JOIN wms.rfid_count_lines l ON l.rfid_count_id = c.id
                """,
                ("occurred", occurredAt.ToUniversalTime())));
        Assert.Equal(
            $"Conteo por RFID de RK-1|Conteo por RFID de RK-1: contó 18 y el sistema tenía 20.|true|true",
            await ScalarAsync<string>(
                database,
                """
                SELECT concat_ws('|', a.note, i.note, (i.source_task_id IS NULL)::text, (i.operation_key IS NULL)::text)
                FROM wms.adjustments a JOIN wms.incidents i ON i.adjustment_id = a.id
                """));
        Assert.Equal(
            $"rfid_count|{countId}|RK-1",
            await ScalarAsync<string>(
                database,
                """
                SELECT concat_ws('|', changed_fields ->> 'source', changed_fields ->> 'rfidCountId', changed_fields ->> 'rackCode')
                FROM audit.entries WHERE action = 'wms.adjustment.proposed' AND resource_id = @id
                """,
                ("id", adjustmentId.ToString())));
    }

    private sealed record Proposed(Plan Plan, Product Product, string Number);

    // 18 leídas de 20 en RK-1-L2-B1, enviadas por el administrador.
    private static async Task<Proposed> ArrangeProposedAsync(TestDatabase database, QepApiFactory factory)
    {
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        return new Proposed(plan, product, Assert.Single(count.Items).AdjustmentNumber!);
    }

    private static async Task<HttpResponseMessage> ApproveAsync(HttpClient approver, AdjustmentDto adjustment) =>
        await ActionRawAsync(approver, adjustment.Id, "approve", new { version = adjustment.Version });

    [Fact]
    public async Task AnotherPersonApprovesAndPostsAndTheCounterCannot()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var proposed = await ArrangeProposedAsync(database, factory);
        var s = proposed.Plan.Setup;
        var adjustment = await GetAdjustmentAsync(s.Manager, proposed.Number);
        using var approver = await ApproverAsync(factory);

        var own = await ApproveAsync(s.Manager, adjustment);
        var approved = await ApproveAsync(approver, adjustment);
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await BodyAsync(approved));
        var posted = await PostRawAsync(
            approver, adjustment.Id, (await approved.Content.ReadFromJsonAsync<AdjustmentDto>(Ct))!.Version);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, own.StatusCode);
        Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(own));
        Assert.True(posted.StatusCode == HttpStatusCode.OK, await BodyAsync(posted));
        Assert.Equal(18m, await OnHandAsync(database, proposed.Plan.Bin2A, proposed.Product.Id, StockStatus.Available));
        Assert.Equal("Resolved", await ScalarAsync<string>(database, "SELECT status FROM wms.incidents"));
    }

    // Otra persona cuenta lo mismo y recibe el ajuste del primero: quien contó no aprueba, sea cual sea el conteo que lo propuso.
    [Fact]
    public async Task WhoeverCountedTheSameDifferenceCannotApproveIt()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var proposed = await ArrangeProposedAsync(database, factory);
        var s = proposed.Plan.Setup;
        using var second = await SecondCounterAsync(factory);
        var again = await SubmitAsync(second, s.WarehouseId, proposed.Plan.Rack, [.. proposed.Product.Epcs.Take(18)]);
        Assert.Equal(proposed.Number, Assert.Single(again.Items).AdjustmentNumber);
        var adjustment = await GetAdjustmentAsync(s.Manager, proposed.Number);
        using var third = await ApproverAsync(factory);

        var denied = await ApproveAsync(second, adjustment);
        var approved = await ApproveAsync(third, adjustment);

        Assert.True(denied.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(denied));
        Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(denied));
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await BodyAsync(approved));
    }

    // Quien cuenta por segunda vez, con permiso de aprobar.
    private static Task<HttpClient> SecondCounterAsync(QepApiFactory factory) =>
        MemberAsync(
            factory,
            "01900000-0000-7000-8000-000000000007",
            WmsPermissions.DocumentRead,
            WmsPermissions.CountPerform,
            WmsPermissions.AdjustmentApprove);

    // El inventario básico puede dejar una ubicación de la estantería en negativo: sobre eso no se propone, y lo demás sí.
    [Fact]
    public async Task ANegativeBalanceDoesNotBringDownTheCountOfTheRack()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var negative = await StockedAsync(factory, plan, "A negativo", 2, 1m, plan.Bin1A);
        Assert.Equal(1, await ExecuteAsync(
            database,
            "UPDATE wms.stock_balances SET on_hand = -3, allows_negative = true WHERE location_id = @bin AND variant_id = @variant",
            ("bin", plan.Bin1A),
            ("variant", negative.Id)));
        var shortage = await StockedAsync(factory, plan, "B falta", 4, 4m, plan.Bin2A);

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. shortage.Epcs.Take(3)]);

        Assert.Equal(
            [(negative.Id, "Differs"), (shortage.Id, "Differs")], count.Items.Select(item => (item.VariantId, item.Status)));
        Assert.Null(count.Items[0].AdjustmentNumber);
        Assert.NotNull(count.Items[1].AdjustmentNumber);
        Assert.Equal(1L, await CountRowsAsync(database, "adjustments"));
    }

    // El ledger no contabiliza un movimiento de hace más de 30 días: devolver ese número dejaría la diferencia sin salida.
    [Fact]
    public async Task AnAdjustmentOutOfTheLedgerWindowIsNotReused()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var proposed = await ArrangeProposedAsync(database, factory);
        var s = proposed.Plan.Setup;
        Assert.Equal(1, await ExecuteAsync(
            database,
            "UPDATE wms.adjustments SET occurred_at = now() - interval '31 days' WHERE number = @number",
            ("number", proposed.Number)));
        string[] epcs = [.. proposed.Product.Epcs.Take(18)];

        var again = await SubmitAsync(s.Manager, s.WarehouseId, proposed.Plan.Rack, epcs);
        var third = await SubmitAsync(s.Manager, s.WarehouseId, proposed.Plan.Rack, epcs);

        var fresh = Assert.Single(again.Items).AdjustmentNumber;
        Assert.NotNull(fresh);
        Assert.NotEqual(proposed.Number, fresh);
        Assert.Equal(fresh, Assert.Single(third.Items).AdjustmentNumber);
        Assert.Equal(2L, await CountRowsAsync(database, "adjustments"));
    }

    // En un muelle de recepción dentro de la estantería, el sobrante entra como Received: mercancía que nadie ha almacenado.
    [Fact]
    public async Task ASurplusInAReceivingBinUnderTheRackIsApprovedAndPosted()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var created = await s.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{s.WarehouseId}/locations",
            new LocationRequest(plan.Level1, "RK-1-L1-R", "Bin", "Receiving", true, false, null, null, null, 0, null),
            Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await BodyAsync(created));
        var dock = (await created.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
        var product = await StockedAsync(factory, plan, "Cuido", 5, 3m, dock);

        var count = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);

        var adjustment = await GetAdjustmentAsync(s.Manager, Assert.Single(count.Items).AdjustmentNumber!);
        using var approver = await ApproverAsync(factory);
        var approved = await ApproveAsync(approver, adjustment);
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await BodyAsync(approved));
        var posted = await PostRawAsync(
            approver, adjustment.Id, (await approved.Content.ReadFromJsonAsync<AdjustmentDto>(Ct))!.Version);
        Assert.True(posted.StatusCode == HttpStatusCode.OK, await BodyAsync(posted));
        Assert.Equal(3m, await OnHandAsync(database, dock, product.Id, StockStatus.Available));
        Assert.Equal(2m, await OnHandAsync(database, dock, product.Id, StockStatus.Received));
    }

    [Fact]
    public async Task IfTheStockChangedTheAdjustmentIsRejectedAndASlotCountOpens()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var proposed = await ArrangeProposedAsync(database, factory);
        var (s, bin) = (proposed.Plan.Setup, proposed.Plan.Bin2A);
        var adjustment = await GetAdjustmentAsync(s.Manager, proposed.Number);
        using var approver = await ApproverAsync(factory);
        await PostAsync(
            factory,
            Batch(s, Entry(s, bin, StockStatus.Available, s.BinA, StockStatus.Available, 1m, variant: proposed.Product.Id)));

        var response = await ApproveAsync(approver, adjustment);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(response));
        Assert.Equal("Rejected", (await GetAdjustmentAsync(s.Manager, proposed.Number)).Status);
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                database,
                """
                SELECT count(*) FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
                WHERE t.type = 'Count' AND t.status NOT IN ('Done', 'Cancelled') AND l.from_location_id = @bin
                """,
                ("bin", bin)));
    }
}
