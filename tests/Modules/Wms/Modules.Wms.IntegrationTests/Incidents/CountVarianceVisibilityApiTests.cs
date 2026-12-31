using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.Incidents.CountVarianceStaleApiTests;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidCountTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskCountApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Incidents;

/// <summary>Sin <c>wms.stock.read</c> un conteo sigue siendo a ciegas después de contado: ni las novedades, ni sus ajustes, ni los
/// errores dicen lo que había (tarjeta 988).</summary>
public sealed class CountVarianceVisibilityApiTests
{
    private const string ApproverSubject = "01900000-0000-7000-8000-000000000006";
    private const string SecondApproverSubject = "01900000-0000-7000-8000-000000000007";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpClient> MemberAsync(QepApiFactory factory, string subject, params string[] permissions) =>
        SeedMemberAsync(factory, subject, permissions).ContinueWith(task => task.Result.Client, TaskScheduler.Default);

    // El JSON crudo y no el DTO: lo que importa es lo que viaja por la red.
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path) =>
        await JsonAsync(await client.GetAsync($"{WmsUrl()}/{path}", Ct));

    private static JsonElement ItemOf(JsonElement page, Guid id) =>
        page.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == id);

    private static void AssertNull(JsonElement element, params string[] properties) =>
        Assert.All(properties, name => Assert.Equal((name, JsonValueKind.Null), (name, element.GetProperty(name).ValueKind)));

    private static void AssertHiddenAdjustment(JsonElement adjustment)
    {
        AssertNull(adjustment, "rejectNote");
        var line = Assert.Single(adjustment.GetProperty("lines").EnumerateArray());
        AssertNull(line, "quantityDelta", "status", "capturedUom", "capturedQty");
        Assert.Empty(line.GetProperty("serials").EnumerateArray());
    }

    private static decimal DeltaOf(JsonElement adjustment) =>
        Assert.Single(adjustment.GetProperty("lines").EnumerateArray()).GetProperty("quantityDelta").GetDecimal();

    private static Task<long> VersionAsync(TestDatabase database, string table, Guid id) =>
        ScalarAsync<long>(database, $"SELECT version FROM wms.{table} WHERE id = @id", ("id", id));

    [Fact]
    public async Task AnOperatorCannotReadWhatACountExpected()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (shortage, adjustmentId, varianceId, counter) = await ArrangeCountedAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var _k = counter;
        var manager = shortage.Setup.Manager;

        var row = ItemOf(await GetJsonAsync(counter, "incidents?pageSize=50"), varianceId);
        var detail = await GetJsonAsync(counter, $"incidents/{varianceId}");
        var listed = ItemOf(await GetJsonAsync(counter, "adjustments?pageSize=50"), adjustmentId);
        var adjustment = await GetJsonAsync(counter, $"adjustments/{adjustmentId}");

        AssertNull(row, "expectedQty");
        Assert.Equal(5m, row.GetProperty("actualQty").GetDecimal());
        AssertNull(detail, "expectedQty", "note", "resolutionNote");
        Assert.Equal(5m, detail.GetProperty("actualQty").GetDecimal());
        AssertHiddenAdjustment(listed);
        AssertHiddenAdjustment(adjustment);
        var complete = await GetJsonAsync(manager, $"incidents/{varianceId}");
        Assert.Equal(8m, complete.GetProperty("expectedQty").GetDecimal());
        Assert.Equal(-3m, DeltaOf(await GetJsonAsync(manager, $"adjustments/{adjustmentId}")));
    }

    // El caso de la tarjeta: contar 0 por RFID no puede devolver, como diferencia, todo lo que había.
    [Fact]
    public async Task AnRfidCountWithQuantityZeroDoesNotRevealTheBalance()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Sin etiquetas", 0, 7m, plan.Bin2A);
        var (_, counter) = await SeedCounterAsync(factory);
        using var _k = counter;

        await SubmitAsync(counter, s.WarehouseId, plan.Rack, [], [(product.Id, 0m)]);

        var adjustmentId = await ScalarAsync<Guid>(database, "SELECT id FROM wms.adjustments");
        var varianceId = await ScalarAsync<Guid>(database, "SELECT id FROM wms.incidents");
        AssertHiddenAdjustment(ItemOf(await GetJsonAsync(counter, "adjustments?pageSize=50"), adjustmentId));
        AssertHiddenAdjustment(await GetJsonAsync(counter, $"adjustments/{adjustmentId}"));
        AssertNull(ItemOf(await GetJsonAsync(counter, "incidents?pageSize=50"), varianceId), "expectedQty");
        AssertNull(await GetJsonAsync(counter, $"incidents/{varianceId}"), "expectedQty", "note", "resolutionNote");
        Assert.Equal(-7m, DeltaOf(await GetJsonAsync(s.Manager, $"adjustments/{adjustmentId}")));
    }

    // Repetir la acción devuelve el recibo de quien contabilizó, tal cual lo vio: se recorta para quien repite sin el permiso.
    [Fact]
    public async Task RepeatingAPostDoesNotRevealTheQuantities()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (shortage, adjustmentId, _, counter) = await ArrangeCountedAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var _k = counter;
        using var approver = await MemberAsync(
            factory, ApproverSubject, WmsPermissions.DocumentRead, WmsPermissions.StockRead, WmsPermissions.AdjustmentApprove);
        using var other = await MemberAsync(
            factory, SecondApproverSubject, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);
        var approved = await JsonAsync(await AdjustmentTestSupport.ActionRawAsync(
            approver, adjustmentId, "approve", new { version = await VersionAsync(database, "adjustments", adjustmentId) }));
        var version = approved.GetProperty("version").GetInt64();
        Assert.Equal(-3m, DeltaOf(await JsonAsync(await AdjustmentTestSupport.PostRawAsync(approver, adjustmentId, version))));

        var repeatedByOther = await JsonAsync(await AdjustmentTestSupport.PostRawAsync(other, adjustmentId, version));
        var repeatedByApprover = await JsonAsync(await AdjustmentTestSupport.PostRawAsync(approver, adjustmentId, version));

        Assert.Equal("Posted", repeatedByOther.GetProperty("status").GetString());
        AssertHiddenAdjustment(repeatedByOther);
        Assert.Equal(-3m, DeltaOf(repeatedByApprover));
    }

    // La clave de una propuesta la pone el cliente: quien la conozca recibe el recibo de quien propuso, así que también se recorta.
    [Fact]
    public async Task RepeatingAProposalDoesNotRevealTheQuantities()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        using var other = await MemberAsync(
            factory, SecondApproverSubject, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentPropose);
        var proposal = AdjustmentTestSupport.Body(s, [AdjustmentTestSupport.Line(s.BinA, s.VariantId, 3m)]);
        var key = NewKey();
        var proposed = await JsonAsync(
            await AdjustmentTestSupport.ProposeRawAsync(s.Manager, proposal, key), HttpStatusCode.Created);

        var repeatedByOther = await JsonAsync(await AdjustmentTestSupport.ProposeRawAsync(other, proposal, key));
        var repeatedByManager = await JsonAsync(await AdjustmentTestSupport.ProposeRawAsync(s.Manager, proposal, key));

        Assert.Equal(proposed.GetProperty("id").GetGuid(), repeatedByOther.GetProperty("id").GetGuid());
        AssertHiddenAdjustment(repeatedByOther);
        Assert.Equal(3m, DeltaOf(repeatedByManager));
    }

    [Fact]
    public async Task ActionsDoNotRevealTheQuantitiesEither()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (shortage, adjustmentId, varianceId, counter) = await ArrangeCountedAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var _k = counter;
        var s = shortage.Setup;
        using var approver = await MemberAsync(
            factory, ApproverSubject, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove,
            WmsPermissions.AdjustmentPropose, WmsPermissions.DiscrepancyResolve);

        var reviewed = await JsonAsync(await approver.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{varianceId}/review",
            new { version = await VersionAsync(database, "incidents", varianceId) },
            Ct));
        var approved = await JsonAsync(await AdjustmentTestSupport.ActionRawAsync(
            approver, adjustmentId, "approve", new { version = await VersionAsync(database, "adjustments", adjustmentId) }));
        var rejected = await JsonAsync(await AdjustmentTestSupport.ActionRawAsync(
            approver, adjustmentId, "reject", new { version = approved.GetProperty("version").GetInt64(), note = "Había 8." }));
        var proposal = AdjustmentTestSupport.Body(s, [AdjustmentTestSupport.Line(s.BinA, s.VariantId, -3m)]);
        var key = NewKey();
        var proposed = await JsonAsync(
            await AdjustmentTestSupport.ProposeRawAsync(approver, proposal, key), HttpStatusCode.Created);
        var proposedAgain = await JsonAsync(await AdjustmentTestSupport.ProposeRawAsync(approver, proposal, key));

        AssertNull(reviewed, "expectedQty", "note", "resolutionNote");
        AssertHiddenAdjustment(approved);
        AssertHiddenAdjustment(rejected);
        AssertHiddenAdjustment(proposed);
        AssertHiddenAdjustment(proposedAgain);
        Assert.Equal(proposed.GetProperty("id").GetGuid(), proposedAgain.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task AStaleCountDoesNotSayTheBalanceWithoutStockRead()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (shortage, adjustmentId, _, counter) = await ArrangeCountedAsync(database, factory);
        using var _r = shortage.ReporterClient;
        using var _k = counter;
        using var approver = await MemberAsync(
            factory, ApproverSubject, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);
        var version = await ScalarAsync<long>(database, "SELECT version FROM wms.adjustments WHERE id = @id", ("id", adjustmentId));
        await ConfirmOneUnitAsync(shortage);

        var response = await AdjustmentTestSupport.ActionRawAsync(approver, adjustmentId, "approve", new { version });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(response));
        var body = await BodyAsync(response);
        Assert.Contains("Se pidió un conteo nuevo.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("había", body, StringComparison.Ordinal);
        Assert.Contains(
            "había 8 y ahora hay 7",
            await ScalarAsync<string>(database, "SELECT reject_note FROM wms.adjustments WHERE id = @id", ("id", adjustmentId)),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOperatorWithoutStockReadIsNotToldTheAvailableQuantity()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 5)]));
        var (_, operatorClient) = await SeedOperatorAsync(factory);
        using var _o = operatorClient;
        var task = await ReadAsync<TaskDto>(await NextRawAsync(operatorClient, s.WarehouseId));
        await AdjustmentTestSupport.PostedAsync(s.Manager, s, s.BinA, -8);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = s.BinA,
                toLocationId = destination,
                quantity = 5,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", NewKey());

        var response = await operatorClient.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.stock.insufficient", await CodeOfAsync(response));
        var body = await BodyAsync(response);
        Assert.Contains("locationCode", body, StringComparison.Ordinal);
        Assert.DoesNotContain("available", body, StringComparison.Ordinal);
    }
}
