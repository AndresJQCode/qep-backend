using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidCountTestSupport;
using static Modules.Wms.IntegrationTests.RfidTagTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>El conteo por RFID de una estantería (tarjeta 974) por HTTP y contra Postgres.</summary>
public sealed class RfidCountApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] Properties(JsonNode node) =>
        [.. node.AsObject().Select(property => property.Key).Order(StringComparer.Ordinal)];

    private static async Task AssertFieldAsync(HttpResponseMessage response, string field)
    {
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, body);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        using var document = JsonDocument.Parse(body);
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), body);
    }

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        Assert.Equal(code, await CodeOfAsync(response));
    }

    // 18 leídas de 20 en un slot: la diferencia que propone un ajuste.
    private static async Task<(Plan Plan, Product Product)> ArrangeShortageAsync(TestDatabase database, QepApiFactory factory)
    {
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        return (plan, await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A));
    }

    [Fact]
    public async Task ARackWithCountsIsNotDeleted()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var rack = await CreateLocationAsync(s.Manager, s.WarehouseId, plan.Aisle, "RK-9", "Rack");
        await InsertCountAsync(database, s.TenantId, s.WarehouseId, rack, Guid.CreateVersion7());

        var response = await s.Manager.DeleteAsync($"{WmsUrl()}/warehouses/{s.WarehouseId}/locations/{rack}", Ct);

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.location.has_stock", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ThePreviewSaysWhetherEachProductMatchesAndWritesNothing()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var matching = await StockedAsync(factory, plan, "A cuadra", 3, 3m, plan.Bin1A);
        var differing = await StockedAsync(factory, plan, "B no cuadra", 5, 5m, plan.Bin2A);
        var untagged = await StockedAsync(factory, plan, "C sin etiquetar", 0, 2m, plan.Bin1B);
        var unexpected = await ProductAsync(factory, plan, "D no esperado", 1);
        var serial = await ProductAsync(factory, plan, "E por serie", 0);
        await SetTrackingAsync(s.Manager, serial.Id, "Serial");
        await ReceiveSerialAsync(factory, s, "SN-1", plan.Bin2A, variant: serial.Id);
        string[] epcs = [.. matching.Epcs, .. differing.Epcs.Take(4), .. unexpected.Epcs, .. NewEpcs(2)];
        var before = await WrittenRowsAsync(database);

        var preview = await PreviewAsync(s.Manager, s.WarehouseId, plan.Rack, epcs);

        Assert.Equal(
            [
                (matching.Id, 3, "Matches"),
                (differing.Id, 4, "Differs"),
                (untagged.Id, 0, "Untagged"),
                (unexpected.Id, 1, "Unexpected"),
                (serial.Id, 0, "SerialTracked"),
            ],
            preview.Items.Select(item => (item.VariantId, item.TagsRead, item.Status)));
        Assert.Equal(2, preview.UnknownTags);
        Assert.Equal("A cuadra", preview.Items[0].ProductName);
        Assert.Equal(before, await WrittenRowsAsync(database));
    }

    [Fact]
    public async Task NeitherAnswerCarriesTheExpectedQuantity()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var single = await StockedAsync(factory, plan, "Un slot", 20, 20m, plan.Bin2A);
        var split = await StockedAsync(factory, plan, "Dos slots", 19, 12m, plan.Bin1A);
        await StockAsync(factory, s, plan.Bin2A, 7m, variant: split.Id);
        string[] epcs = [.. single.Epcs.Take(18), .. split.Epcs.Take(7)];
        const string key = "2c6a5c0e-1a2b-4c3d-8e9f-000000000001";

        var preview = JsonNode.Parse(await BodyAsync(await PreviewRawAsync(s.Manager, s.WarehouseId, plan.Rack, epcs)))!;
        var response = await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, epcs), key);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var submit = JsonNode.Parse(await BodyAsync(response))!;
        var receipt = JsonNode.Parse(await ScalarAsync<string>(
            database, "SELECT response_json::text FROM wms.operation_receipts WHERE idempotency_key = @key", ("key", key)))!;

        string[] previewItem = ["code", "productName", "status", "tagsRead", "variantId", "variantName"];
        string[] submitItem =
            ["adjustmentNumber", "code", "productName", "status", "tagsRead", "taskNumbers", "variantId", "variantName"];
        foreach (var (answer, item) in new[] { (preview, previewItem), (submit, submitItem), (receipt, submitItem) })
        {
            Assert.Equal(["items", "unknownTags"], Properties(answer));
            Assert.Equal(2, answer["items"]!.AsArray().Count);
            Assert.All(answer["items"]!.AsArray(), entry => Assert.Equal(item, Properties(entry!)));
        }
    }

    [Fact]
    public async Task ReservedStockAndEveryPlaceUnderTheRackCount()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Repartido", 13, 4m, plan.Bin1A);
        await StockAsync(factory, s, plan.Bin2A, 6m, variant: product.Id);
        await StockAsync(factory, s, plan.Bin1B, 3m, variant: product.Id);
        // Fuera de la estantería: no suma.
        await StockAsync(factory, s, s.BinA, 7m, variant: product.Id);
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", plan.Bin1B));
        Assert.Equal(1, await ExecuteAsync(
            database,
            "UPDATE wms.stock_balances SET reserved = 5 WHERE location_id = @id AND variant_id = @variant",
            ("id", plan.Bin2A),
            ("variant", product.Id)));

        var preview = await PreviewAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);

        Assert.Equal("Matches", Assert.Single(preview.Items).Status);
    }

    [Fact]
    public async Task BadRequestsAnswerTheirCode()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 1, 1m, plan.Bin2A);
        var otherWarehouse = await CreateWarehouseAsync(s.Manager, "MDE");
        var before = await WrittenRowsAsync(database);

        await AssertFieldAsync(
            await PreviewRawAsync(s.Manager, s.WarehouseId, plan.Rack, [.. Enumerable.Repeat("ABCD", 2001)]), "epcs");
        await AssertFieldAsync(await PreviewRawAsync(s.Manager, s.WarehouseId, plan.Rack, ["ABCD", "XYZ"]), "epcs[1]");
        await AssertFieldAsync(await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, null)), "epcs");
        await AssertFieldAsync(
            await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [], [(Guid.CreateVersion7(), 1m)])),
            "quantities[0].variantId");
        await AssertFieldAsync(
            await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [], [(product.Id, 1.5m)])),
            "quantities[0].quantity");
        await AssertCodeAsync(
            await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Bin1A, [])),
            HttpStatusCode.UnprocessableEntity,
            "wms.rfid_count.location_not_rack");
        await AssertCodeAsync(
            await PreviewRawAsync(s.Manager, s.WarehouseId, Guid.CreateVersion7(), []),
            HttpStatusCode.NotFound,
            "wms.location.not_found");
        await AssertCodeAsync(
            await PreviewRawAsync(s.Manager, otherWarehouse.Id, plan.Rack, []), HttpStatusCode.NotFound, "wms.location.not_found");
        await AssertCodeAsync(
            await PreviewRawAsync(s.Manager, Guid.CreateVersion7(), plan.Rack, []),
            HttpStatusCode.NotFound,
            "wms.warehouse.not_found");
        await AssertCodeAsync(
            await SubmitRawAsync(
                s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [], occurredAt: DateTimeOffset.UtcNow.AddDays(-31))),
            HttpStatusCode.UnprocessableEntity,
            "wms.movement.occurred_at_out_of_range");
        await AssertCodeAsync(
            await s.Manager.PostAsJsonAsync(CountsUrl(s.WarehouseId), SubmitBody(plan.Rack, []), Ct),
            HttpStatusCode.PreconditionRequired,
            "wms.idempotency_key_required");

        Assert.Equal(before, await WrittenRowsAsync(database));
    }

    [Fact]
    public async Task BadPlacementsAnswerTheirCode()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var product = await ProductAsync(factory, plan, "Cuido", 1);
        var otherRack = await CreateLocationAsync(s.Manager, s.WarehouseId, plan.Aisle, "RK-9", "Rack");
        var otherBin = await CreateLocationAsync(s.Manager, s.WarehouseId, otherRack, "RK-9-B1", "Bin", stores: true);
        var otherWarehouse = await CreateWarehouseAsync(s.Manager, "MDE");
        var warehouseRack = await CreateRackAsync(s.Manager, otherWarehouse.Id);
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var theirWarehouse = (await CreateWarehouseAsync(other, "BOG", OtherTenantId)).Id;
        var theirRack = await CreateRackAsync(other, theirWarehouse, OtherTenantId);
        var theirVariant = await CreateVariantAsync(factory, "CX-21", null, [12], name: "Cuido ajeno", tenantId: OtherTenantId);
        var before = await WrittenRowsAsync(database);

        Task<HttpResponseMessage> PlaceAsync(params (Guid VariantId, Guid LocationId)[] placements) =>
            SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, product.Epcs, placements: placements));

        foreach (var missing in new[] { Guid.CreateVersion7(), warehouseRack, theirRack })
        {
            await AssertCodeAsync(await PlaceAsync((product.Id, missing)), HttpStatusCode.NotFound, "wms.location.not_found");
        }

        // Un bin de otra estantería, la estantería misma, un nivel y una virtual.
        foreach (var notASlot in new[] { otherBin, plan.Rack, plan.Level1, s.Supplier })
        {
            await AssertCodeAsync(
                await PlaceAsync((product.Id, notASlot)),
                HttpStatusCode.UnprocessableEntity,
                "wms.rfid_count.slot_not_in_rack");
        }

        await AssertFieldAsync(await PlaceAsync((Guid.CreateVersion7(), plan.Bin1A)), "placements[0].variantId");
        await AssertFieldAsync(await PlaceAsync((theirVariant, plan.Bin1A)), "placements[0].variantId");
        await AssertFieldAsync(await PlaceAsync((product.Id, plan.Bin1A), (product.Id, plan.Bin2A)), "placements");

        Assert.Equal(before, await WrittenRowsAsync(database));
        Assert.Equal(0L, await CountRowsAsync(database, "tasks"));
    }

    [Fact]
    public async Task OnlyCountPerformOpensTheRoutes()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        using var reader = CreateReader(factory);
        using var counter = CreateClient(factory, SubjectId, TenantId, WmsPermissions.CountPerform);

        var deniedPreview = await PreviewRawAsync(reader, s.WarehouseId, plan.Rack, []);
        var deniedSubmit = await SubmitRawAsync(reader, s.WarehouseId, SubmitBody(plan.Rack, []));
        var preview = await PreviewRawAsync(counter, s.WarehouseId, plan.Rack, []);

        Assert.Equal(HttpStatusCode.Forbidden, deniedPreview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSubmit.StatusCode);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantNeitherSeesNorTouchesTheRack()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var ours = await StockedAsync(factory, plan, "Cuido", 1, 1m, plan.Bin2A);
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var theirWarehouse = (await CreateWarehouseAsync(other, "BOG", OtherTenantId)).Id;
        var theirRack = await CreateRackAsync(other, theirWarehouse, OtherTenantId);
        var theirs = await CreateVariantAsync(factory, "CX-20", null, [12], name: "Cuido ajeno", tenantId: OtherTenantId);
        await AssignAsync(other, theirs, ours.Epcs, tenantId: OtherTenantId);

        var theirRead = await PreviewAsync(other, theirWarehouse, theirRack, ours.Epcs, OtherTenantId);
        var ourRead = await PreviewAsync(s.Manager, s.WarehouseId, plan.Rack, ours.Epcs);

        Assert.Equal(theirs, Assert.Single(theirRead.Items).VariantId);
        Assert.Equal(ours.Id, Assert.Single(ourRead.Items).VariantId);
        await AssertCodeAsync(
            await PreviewRawAsync(other, theirWarehouse, plan.Rack, ours.Epcs, OtherTenantId),
            HttpStatusCode.NotFound,
            "wms.location.not_found");
        await AssertCodeAsync(
            await PreviewRawAsync(other, s.WarehouseId, plan.Rack, ours.Epcs), HttpStatusCode.Forbidden, "authorization.denied");
        await AssertCodeAsync(
            await SubmitRawAsync(other, s.WarehouseId, SubmitBody(plan.Rack, ours.Epcs)),
            HttpStatusCode.Forbidden,
            "authorization.denied");
        await AssertFieldAsync(
            await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [], [(theirs, 1m)])),
            "quantities[0].variantId");
        Assert.Equal(0L, await CountRowsAsync(database, "rfid_counts"));
    }

    [Fact]
    public async Task TheSameKeyRepliesTheSameAndWritesNothingMore()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeShortageAsync(database, factory);
        var s = plan.Setup;
        var body = SubmitBody(plan.Rack, [.. product.Epcs.Take(18)]);
        const string key = "2c6a5c0e-1a2b-4c3d-8e9f-000000000002";

        var first = await SubmitRawAsync(s.Manager, s.WarehouseId, body, key);
        var replay = await SubmitRawAsync(s.Manager, s.WarehouseId, body, key);
        var other = await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, []), key);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        // El recibo se guarda en jsonb: la repetición es el mismo documento, no los mismos bytes.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(await BodyAsync(first)), JsonNode.Parse(await BodyAsync(replay))));
        await AssertCodeAsync(other, HttpStatusCode.Conflict, "wms.idempotency_key_reused");
        Assert.Equal(1L, await CountRowsAsync(database, "rfid_counts"));
        Assert.Equal(1L, await CountRowsAsync(database, "adjustments"));
    }

    [Fact]
    public async Task ReadingAgainTheSameDifferenceReusesItsAdjustment()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeShortageAsync(database, factory);
        var s = plan.Setup;

        var first = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var again = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);

        var number = Assert.Single(first.Items).AdjustmentNumber;
        Assert.NotNull(number);
        Assert.Equal(number, Assert.Single(again.Items).AdjustmentNumber);
        Assert.Equal(2L, await CountRowsAsync(database, "rfid_counts"));
        Assert.Equal(1L, await CountRowsAsync(database, "adjustments"));
        Assert.Equal(1L, await CountRowsAsync(database, "incidents"));

        var different = await SubmitAsync(s.Manager, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(17)]);

        Assert.NotEqual(number, Assert.Single(different.Items).AdjustmentNumber);
        Assert.Equal(2L, await CountRowsAsync(database, "adjustments"));
    }

    // La que manda: un scope retiene el candado. Task.WhenAll solo podría pasar sin candado.
    [Fact]
    public async Task ASecondCountOfTheRackWaitsForTheFirst()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeShortageAsync(database, factory);
        var s = plan.Setup;
        // Calienta el camino sin escribir: la espera de abajo no se puede explicar por un host frío.
        await PreviewAsync(s.Manager, s.WarehouseId, plan.Rack, product.Epcs);
        await AssertCodeAsync(
            await SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Bin2A, [])),
            HttpStatusCode.UnprocessableEntity,
            "wms.rfid_count.location_not_rack");

        await using var scope = factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        Task<HttpResponseMessage> waiting;
        await using (await unitOfWork.BeginTransactionAsync(Ct))
        {
            await unitOfWork.LockAsync(RfidCountLock.KeyFor(s.TenantId, plan.Rack), Ct);

            waiting = SubmitRawAsync(s.Manager, s.WarehouseId, SubmitBody(plan.Rack, [.. product.Epcs.Take(18)]));
            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

            Assert.False(waiting.IsCompleted, "The count did not wait for the lock.");
            Assert.Equal(0L, await CountRowsAsync(database, "rfid_counts"));
        }

        var response = await waiting;
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        Assert.Equal(1L, await CountRowsAsync(database, "rfid_counts"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoSimultaneousCountsLeaveOneAdjustment(bool sameKey)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (plan, product) = await ArrangeShortageAsync(database, factory);
        var s = plan.Setup;
        var body = SubmitBody(plan.Rack, [.. product.Epcs.Take(18)]);
        var key = sameKey ? Guid.NewGuid().ToString() : null;

        var responses = await Task.WhenAll(
            SubmitRawAsync(s.Manager, s.WarehouseId, body, key),
            SubmitRawAsync(s.Manager, s.WarehouseId, body, key));

        var answers = new List<RfidCountDto>();
        foreach (var response in responses)
        {
            answers.Add(await ReadAsync<RfidCountDto>(response));
        }

        Assert.Single(answers.Select(answer => Assert.Single(answer.Items).AdjustmentNumber).Distinct());
        Assert.Equal(sameKey ? 1L : 2L, await CountRowsAsync(database, "rfid_counts"));
        Assert.Equal(1L, await CountRowsAsync(database, "adjustments"));
        Assert.Equal(1L, await CountRowsAsync(database, "incidents"));
    }
}
