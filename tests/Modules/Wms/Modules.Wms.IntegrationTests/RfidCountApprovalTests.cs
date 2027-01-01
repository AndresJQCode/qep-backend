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

/// <summary>Quién no aprueba un ajuste cuando hubo un conteo por RFID (tarjeta 988): quien reportó una novedad de esa misma clave y
/// quien contó, o mandó a contar, antes de un recuento. En todas aprueba un tercero.</summary>
public sealed class RfidCountApprovalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Plan> ArrangeRackAsync(TestDatabase database, QepApiFactory factory) =>
        ArrangePlanAsync(database, factory, withLayout: false);

    private static async Task<HttpClient> MemberAsync(QepApiFactory factory, int number, params string[] permissions) =>
        (await SeedMemberAsync(factory, $"01900000-0000-7000-8000-0000000000{number}", permissions)).Client;

    // Cuenta y puede aprobar: lo único que le puede negar la aprobación es haber participado.
    private static Task<HttpClient> CounterAsync(QepApiFactory factory, int number) =>
        MemberAsync(
            factory, number, WmsPermissions.DocumentRead, WmsPermissions.CountPerform, WmsPermissions.AdjustmentApprove);

    // Reporta novedades desde una tarea de movimiento y puede aprobar.
    private static Task<HttpClient> ReporterAsync(QepApiFactory factory, int number) =>
        MemberAsync(
            factory, number, WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform, WmsPermissions.AdjustmentApprove);

    private static Task<HttpClient> ThirdAsync(QepApiFactory factory) =>
        MemberAsync(factory, 69, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);

    private static async Task<Guid> ReportMismatchAsync(
        HttpClient reporter, Guid warehouseId, Guid location, Guid variant, Guid? lot = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{WmsUrl()}/incidents")
        {
            Content = JsonContent.Create(new
            {
                warehouseId,
                type = "LocationMismatch",
                locationId = location,
                variantId = variant,
                lotId = lot,
                note = "No está donde debería",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await reporter.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return (await Tasks.TaskApiSupport.ReadAsync<IncidentDto>(response)).Id;
    }

    private static async Task<AdjustmentDto> ProposedAsync(HttpClient manager) =>
        Assert.Single(
            (await manager.GetFromJsonAsync<AdjustmentPageDto>($"{WmsUrl()}/adjustments?pageSize=50", Ct))!.Items,
            item => item.Status == "Proposed");

    private static Task<HttpResponseMessage> ApproveAsync(HttpClient approver, AdjustmentDto adjustment) =>
        AdjustmentTestSupport.ActionRawAsync(approver, adjustment.Id, "approve", new { version = adjustment.Version });

    private static async Task AssertSelfResolutionAsync(HttpClient approver, AdjustmentDto adjustment)
    {
        var response = await ApproveAsync(approver, adjustment);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.incident.self_resolution", await CodeOfAsync(response));
    }

    private static async Task AssertApprovedAsync(HttpClient approver, AdjustmentDto adjustment)
    {
        var response = await ApproveAsync(approver, adjustment);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    private static async Task AssertStaleAsync(HttpClient approver, AdjustmentDto adjustment)
    {
        var response = await ApproveAsync(approver, adjustment);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.adjustment.count_stale", await CodeOfAsync(response));
    }

    // Toma el siguiente conteo y lo cierra con lo que haya en el slot que le tocó.
    private static async Task CountNextAsync(HttpClient counter, Guid warehouseId, Func<Guid, decimal> countedAt)
    {
        var task = await Tasks.TaskApiSupport.ReadAsync<TaskDto>(await NextRawAsync(counter, warehouseId));
        var location = task.Lines[0].FromLocationId;
        var response = await CountRawAsync(
            counter,
            task.Id,
            task.Lines[0].Id,
            CountBody(task.LeaseToken!.Value, location, countedAt(location)),
            Guid.NewGuid().ToString());
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
    }

    // Saca unidades del slot por el ledger: el saldo ya no es el que se contó.
    private static Task<LedgerPosting> MoveOutAsync(QepApiFactory factory, LedgerSetup s, Guid bin, Guid variant, decimal quantity) =>
        PostAsync(factory, Batch(s, Entry(s, bin, StockStatus.Available, s.BinA, StockStatus.Available, quantity, variant: variant)));

    [Fact]
    public async Task WhoReportedTheSlotCannotApproveWhatRfidFound()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        using var reporter = await ReporterAsync(factory, 61);
        using var counter = await CounterAsync(factory, 62);
        using var third = await ThirdAsync(factory);
        await ReportMismatchAsync(reporter, s.WarehouseId, plan.Bin2A, product.Id);

        await SubmitAsync(counter, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var adjustment = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(reporter, adjustment);
        await AssertApprovedAsync(third, adjustment);
    }

    [Fact]
    public async Task AReportAlreadyResolvedStillCounts()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        using var reporter = await ReporterAsync(factory, 61);
        using var counter = await CounterAsync(factory, 62);
        using var third = await ThirdAsync(factory);
        var incident = await ReportMismatchAsync(reporter, s.WarehouseId, plan.Bin2A, product.Id);
        var version = await ScalarAsync<long>(database, "SELECT version FROM wms.incidents WHERE id = @id", ("id", incident));
        var resolved = await s.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incident}/resolve", new { version, resolution = "Accept", note = "Revisado" }, Ct);
        Assert.True(resolved.StatusCode == HttpStatusCode.OK, await BodyAsync(resolved));

        await SubmitAsync(counter, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var adjustment = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(reporter, adjustment);
        await AssertApprovedAsync(third, adjustment);
    }

    [Fact]
    public async Task AReportOfAnotherSlotDoesNotCount()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        using var reporter = await ReporterAsync(factory, 61);
        using var counter = await CounterAsync(factory, 62);
        await ReportMismatchAsync(reporter, s.WarehouseId, plan.Bin1A, product.Id);

        await SubmitAsync(counter, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);

        await AssertApprovedAsync(reporter, await ProposedAsync(s.Manager));
    }

    // Con dos slots la diferencia la encuentra un Count que no verifica la novedad de A, ya resuelta: a A sólo lo excluye la clave.
    [Fact]
    public async Task AResolvedReportCountsWhenRfidLeftTheSlotToBeCounted()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 12m, plan.Bin1A);
        await StockAsync(factory, s, plan.Bin2A, 8m, variant: product.Id);
        using var reporter = await ReporterAsync(factory, 61);
        using var verifier = await CounterAsync(factory, 62);
        using var rfid = await CounterAsync(factory, 63);
        using var slot = await CounterAsync(factory, 64);
        using var third = await ThirdAsync(factory);
        var incident = await ReportMismatchAsync(reporter, s.WarehouseId, plan.Bin1A, product.Id);
        await CountNextAsync(verifier, s.WarehouseId, _ => 12m);
        Assert.Equal(
            "Resolved",
            await ScalarAsync<string>(database, "SELECT status FROM wms.incidents WHERE id = @id", ("id", incident)));
        await SubmitAsync(rfid, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        await CountNextAsync(slot, s.WarehouseId, location => location == plan.Bin1A ? 10m : 8m);
        await CountNextAsync(slot, s.WarehouseId, location => location == plan.Bin1A ? 10m : 8m);
        var adjustment = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(reporter, adjustment);
        await AssertApprovedAsync(third, adjustment);
    }

    // La misma clave: el lote de la clave o ninguno y, en el muelle, Received junto con Available (lo que se reporta sin estado).
    [Theory]
    [InlineData("same lot", false)]
    [InlineData("no lot", false)]
    [InlineData("other lot", true)]
    [InlineData("received at the dock", false)]
    public async Task AReportOfTheSameKeyExcludesItsReporter(string reported, bool reporterApproves)
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await ProductAsync(factory, plan, "Cuido", 20);
        var location = plan.Bin2A;
        Guid? stockLot = null;
        Guid? reportedLot = null;
        var status = StockStatus.Available;
        if (reported == "received at the dock")
        {
            var created = await s.Manager.PostAsJsonAsync(
                $"{WmsUrl()}/warehouses/{s.WarehouseId}/locations",
                new LocationRequest(plan.Level1, "RK-1-L1-R", "Bin", "Receiving", true, false, null, null, null, 0, null),
                Ct);
            Assert.True(created.StatusCode == HttpStatusCode.Created, await BodyAsync(created));
            location = (await created.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
            status = StockStatus.Received;
        }
        else
        {
            await SetTrackingAsync(s.Manager, product.Id, "Lot");
            stockLot = await CreateLotAsync(factory, s, product.Id, "L1");
            reportedLot = reported switch
            {
                "same lot" => stockLot,
                "other lot" => await CreateLotAsync(factory, s, product.Id, "L2"),
                _ => null,
            };
        }

        await SeedBalanceAsync(database, s, new StockKey(s.OwnerId, location, product.Id, stockLot, status), 20m);
        using var reporter = await ReporterAsync(factory, 61);
        using var counter = await CounterAsync(factory, 62);
        await ReportMismatchAsync(reporter, s.WarehouseId, location, product.Id, reportedLot);

        await SubmitAsync(counter, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var adjustment = await ProposedAsync(s.Manager);

        if (reporterApproves)
        {
            await AssertApprovedAsync(reporter, adjustment);
        }
        else
        {
            await AssertSelfResolutionAsync(reporter, adjustment);
        }
    }

    // El caso de la tarjeta: RFID en dos slots, un Count por slot, el saldo cambia, se rechaza y otra persona recuenta.
    [Fact]
    public async Task WhoCountedByRfidCannotApproveTheRecountOfASlot()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 12m, plan.Bin1A);
        await StockAsync(factory, s, plan.Bin2A, 8m, variant: product.Id);
        using var rfid = await CounterAsync(factory, 61);
        using var slot = await CounterAsync(factory, 62);
        using var recounter = await CounterAsync(factory, 63);
        using var third = await ThirdAsync(factory);
        await SubmitAsync(rfid, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        await CountNextAsync(slot, s.WarehouseId, location => location == plan.Bin1A ? 12m : 6m);
        await CountNextAsync(slot, s.WarehouseId, location => location == plan.Bin1A ? 12m : 6m);
        var adjustment = await ProposedAsync(s.Manager);
        await MoveOutAsync(factory, s, plan.Bin2A, product.Id, 1m);
        await AssertStaleAsync(third, adjustment);
        await CountNextAsync(recounter, s.WarehouseId, _ => 5m);
        var recounted = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(rfid, recounted);
        await AssertSelfResolutionAsync(slot, recounted);
        await AssertApprovedAsync(third, recounted);
    }

    [Fact]
    public async Task WhoCountedByRfidCannotApproveTheRecountByTask()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        using var rfid = await CounterAsync(factory, 61);
        using var recounter = await CounterAsync(factory, 62);
        using var third = await ThirdAsync(factory);
        await SubmitAsync(rfid, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var adjustment = await ProposedAsync(s.Manager);
        await MoveOutAsync(factory, s, plan.Bin2A, product.Id, 1m);
        await AssertStaleAsync(third, adjustment);
        await CountNextAsync(recounter, s.WarehouseId, _ => 17m);
        var recounted = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(rfid, recounted);
        await AssertApprovedAsync(third, recounted);
    }

    // Tras el rechazo otra persona vuelve a leer la estantería: el ajuste nuevo no sale de ningún Count.
    [Fact]
    public async Task WhoCountedByTaskCannotApproveARecountMadeByRfid()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        using var reporter = await ReporterAsync(factory, 61);
        using var first = await CounterAsync(factory, 62);
        using var rfid = await CounterAsync(factory, 63);
        using var third = await ThirdAsync(factory);
        await ReportMismatchAsync(reporter, s.WarehouseId, plan.Bin2A, product.Id);
        await CountNextAsync(first, s.WarehouseId, _ => 18m);
        var adjustment = await ProposedAsync(s.Manager);
        await MoveOutAsync(factory, s, plan.Bin2A, product.Id, 1m);
        await AssertStaleAsync(third, adjustment);
        await SubmitAsync(rfid, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(17)]);
        var recounted = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(first, recounted);
        await AssertApprovedAsync(third, recounted);
    }

    [Fact]
    public async Task WhoCountedOrReusedByRfidCannotApproveARecountMadeByRfid()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 20m, plan.Bin2A);
        using var first = await CounterAsync(factory, 61);
        using var reused = await CounterAsync(factory, 62);
        using var again = await CounterAsync(factory, 63);
        using var third = await ThirdAsync(factory);
        await SubmitAsync(first, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        await SubmitAsync(reused, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        var adjustment = await ProposedAsync(s.Manager);
        await MoveOutAsync(factory, s, plan.Bin2A, product.Id, 1m);
        await AssertStaleAsync(third, adjustment);
        await SubmitAsync(again, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(17)]);
        var recounted = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(first, recounted);
        await AssertSelfResolutionAsync(reused, recounted);
        await AssertApprovedAsync(third, recounted);
    }

    // Quien leyó dos slots dejó los Count de los que salió la primera diferencia: también cuando lo que la recuenta es otra lectura,
    // una vez el producto quedó en un solo slot.
    [Fact]
    public async Task WhoLeftTheSlotCountByRfidCannotApproveARecountMadeByRfid()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangeRackAsync(database, factory);
        var s = plan.Setup;
        var product = await StockedAsync(factory, plan, "Cuido", 20, 12m, plan.Bin1A);
        await StockAsync(factory, s, plan.Bin2A, 8m, variant: product.Id);
        using var first = await CounterAsync(factory, 61);
        using var slot = await CounterAsync(factory, 62);
        using var again = await CounterAsync(factory, 63);
        using var third = await ThirdAsync(factory);
        await SubmitAsync(first, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(18)]);
        await CountNextAsync(slot, s.WarehouseId, location => location == plan.Bin1A ? 12m : 6m);
        await CountNextAsync(slot, s.WarehouseId, location => location == plan.Bin1A ? 12m : 6m);
        var adjustment = await ProposedAsync(s.Manager);
        await MoveOutAsync(factory, s, plan.Bin1A, product.Id, 12m);
        await MoveOutAsync(factory, s, plan.Bin2A, product.Id, 1m);
        await AssertStaleAsync(third, adjustment);
        await SubmitAsync(again, s.WarehouseId, plan.Rack, [.. product.Epcs.Take(5)]);
        var recounted = await ProposedAsync(s.Manager);

        await AssertSelfResolutionAsync(first, recounted);
        await AssertApprovedAsync(third, recounted);
    }
}
