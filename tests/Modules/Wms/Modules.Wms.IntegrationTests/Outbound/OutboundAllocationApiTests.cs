using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Asignar a mano y cancelar (spec T5 §5.3, §5.4, §6.3, §6.5): lo apartado por ubicación, la demanda que sigue viendo lo que faltó,
/// la idempotencia, el 412 y la auditoría atómica.</summary>
public sealed class OutboundAllocationApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConvertingKeepsTheDemandRemainderAsDemand()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 3);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        var dto = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal("Short", dto.Status);
        Assert.Equal(3m, dto.QuantityAllocated);
        Assert.Equal(2m, dto.QuantityShort);
        var line = dto.Lines.Single();
        Assert.Equal("Short", line.LineStatus);
        var allocation = Assert.Single(line.Allocations);
        Assert.Equal((f.Bin, 3m, "Pickable"), (allocation.LocationId, allocation.Quantity, allocation.Kind));
        // reservado = asignado + demanda restante = pedido: lo que no se pudo apartar por ubicación sigue visible como demanda.
        Assert.Equal("Released:5,Open:2", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal("Open:3", await f.ReservationsAsync(order.Id, located: true));
        Assert.Equal(3m, await f.ReservedAtAsync(f.Bin));
        Assert.Equal(["allocate", "cancel"], dto.AllowedActions);
    }

    [Fact]
    public async Task LinesTheBasicInventorySkippedAreAllocatedFromTheSnapshot()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 4);
        var line = f.Line(4);
        // Sin reserva de demanda (lote o serie de un pedido reservado antes de la tarjeta 945): la fuente es la foto del pedido.
        var order = await f.ReservedOrderAsync([line], skipDemandFor: new HashSet<Guid> { line.LineId });
        var released = await f.ReleaseAsync(order.Id);

        var dto = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal("Allocated", dto.Status);
        Assert.Equal(4m, dto.QuantityAllocated);
        Assert.Equal("", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal("Open:4", await f.ReservationsAsync(order.Id, located: true));
        Assert.Equal(4m, await f.ReservedAtAsync(f.Bin));
    }

    // Tarjeta 945: un pedido de lote o serie resta al reservar (demanda) y, al asignarse, pasa a lo reservado del saldo sin restar otra vez.
    [Theory]
    [InlineData("Lot")]
    [InlineData("Serial")]
    public async Task AllocatingALotOrSerialLineDoesNotDiscountItTwice(string tracking)
    {
        await using var f = await OutboundFixture.CreateAsync();
        if (tracking == "Lot")
        {
            await SetTrackingAsync(f.Manager, f.Variant, tracking, tracksExpiry: false);
            var lot = await WmsLedgerSeeding.CreateLotAsync(f.Factory, f.Setup, f.Variant, "L-1");
            await f.StockAsync(f.Bin, 3, lot: lot);
        }
        else
        {
            await SetTrackingAsync(f.Manager, f.Variant, tracking, tracksExpiry: false);
            foreach (var serial in new[] { "S-1", "S-2", "S-3" })
            {
                await WmsLedgerSeeding.ReceiveSerialAsync(f.Factory, f.Setup, serial, f.Bin);
            }
        }

        async Task<decimal> AvailableAsync()
        {
            using var summary = System.Text.Json.JsonDocument.Parse(
                await BodyAsync(await f.Manager.GetAsync($"{WmsUrl()}/stock/summary?variantId={f.Variant}", Ct)));
            return summary.RootElement.GetProperty("available").GetDecimal();
        }

        var order = f.UnseenOrder([f.Line(2)]);
        await f.ApplyCreatedAsync(order);
        Assert.Equal(1m, await AvailableAsync());

        var released = await f.ReleaseAsync(order.Id);
        var allocated = await f.AllocateAsync(released.Id, released.Version);
        Assert.Equal(1m, await AvailableAsync());
        Assert.Equal("Released:2", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal("Open:2", await f.ReservationsAsync(order.Id, located: true));

        var cancelled = await f.CancelRawAsync(allocated.Id, allocated.Version);
        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.Equal(3m, await AvailableAsync());
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: false), StringComparison.Ordinal);
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllocateIsIdempotentAndOnlyFillsWhatIsMissing()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 3);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);
        var first = await f.AllocateAsync(released.Id, released.Version);

        // Sin stock nuevo, repetir no aparta nada más.
        var same = await f.AllocateAsync(first.Id, first.Version);
        Assert.Equal(3m, same.QuantityAllocated);
        Assert.Equal(3m, await f.TotalReservedAsync());

        // Llega stock y sólo se aparta lo que faltaba.
        await f.StockAsync(f.Bin, 4);
        var filled = await f.AllocateAsync(same.Id, same.Version);

        Assert.Equal("Allocated", filled.Status);
        Assert.Equal(5m, filled.QuantityAllocated);
        Assert.Equal(0m, filled.QuantityShort);
        Assert.Equal(5m, await f.ReservedAtAsync(f.Bin));
        Assert.Equal("Open:3,Open:2", await f.ReservationsAsync(order.Id, located: true));
        Assert.Equal("Released:5,Released:2", await f.ReservationsAsync(order.Id, located: false));

        // Un pedido Allocated ya no se asigna.
        var refused = await f.AllocateRawAsync(filled.Id, filled.Version);
        Assert.Equal((HttpStatusCode)422, refused.StatusCode);
        Assert.Equal("wms.outbound.invalid_transition", await CodeOfAsync(refused));
    }

    [Fact]
    public async Task AllocateWithAStaleVersionIs412AndLeavesNoAudit()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 5);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        var response = await f.AllocateRawAsync(released.Id, released.Version + 7);

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal(0m, await f.TotalReservedAsync());
        Assert.Equal(0, await CountAuditEntriesAsync(f.Factory, "wms.outbound.allocated", released.Id.ToString()));
    }

    // Riesgo T8 #7 (anterior a T8): un pedido por una fracción que la variante no admite no se aparta entero. El Pick pediría tomar 2,5 y el ledger
    // rechazaría la toma siempre; se aparta lo que la variante puede expresar y el resto queda corto, como ya hace el cruce.
    [Fact]
    public async Task AllocationTruncatesToTheVariantPrecision()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 5);
        var order = await f.ReservedOrderAsync([f.Line(2.5m)]);
        var released = await f.ReleaseAsync(order.Id);
        Assert.Equal(1, await ExecuteAsync(f.Database, "UPDATE wms.variant_profiles SET base_uom_precision = 0 WHERE variant_id = @v", ("v", f.Variant)));

        var dto = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal(("Short", 2m, 0.5m), (dto.Status, dto.QuantityAllocated, dto.QuantityShort));
        Assert.Equal(2m, await f.ReservedAtAsync(f.Bin));
    }

    [Fact]
    public async Task ShortLineStaysVisibleInTheSummary()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        var dto = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal("Short", dto.Status);
        Assert.Equal(5m, dto.QuantityShort);
        // La demanda sigue intacta: el resumen de stock no se «desreserva».
        Assert.Equal("Open:5", await f.ReservationsAsync(order.Id, located: false));
        var page = (await f.Manager.GetFromJsonAsync<OutboundOrderPageDto>($"{f.Url}/outbound-orders?status=Short", Ct))!;
        var summary = Assert.Single(page.Items);
        Assert.Equal((5m, 0m, "Short"), (summary.QuantityShort, summary.QuantityAllocated, summary.Status));
        Assert.Empty((await f.Manager.GetFromJsonAsync<OutboundOrderPageDto>($"{f.Url}/outbound-orders?status=Allocated", Ct))!.Items);
    }

    [Fact]
    public async Task AllocationFollowsFefoAcrossLotsAndSkipsBlockedLocations()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SetTrackingAsync(f.Manager, f.Variant, "Lot", tracksExpiry: true);
        var late = await CreateLotWithExpiryAsync(f, "LATE", new DateOnly(2027, 6, 1));
        var early = await CreateLotWithExpiryAsync(f, "EARLY", new DateOnly(2027, 1, 1));
        var blocked = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-03");
        await f.StockAsync(f.Bin, 4, lot: late);
        await f.StockAsync(f.Bin, 3, lot: early);
        await f.StockAsync(blocked.Id, 9, lot: early);
        await ExecuteAsync(f.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @l", ("l", blocked.Id));
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        var dto = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal("Allocated", dto.Status);
        var allocations = dto.Lines.Single().Allocations;
        Assert.Equal([("EARLY", 3m), ("LATE", 2m)], allocations.OrderBy(a => a.ExpiresOn).Select(a => (a.LotCode!, a.Quantity)));
        Assert.Equal(0m, await f.ReservedAtAsync(blocked.Id, lot: early));
    }

    // T6 §5.2: lo que está en la mano (HANDLING) o ya entregado en empaque (Packing) no se vuelve a apartar ni se sugiere para guardar;
    // los lectores filtran por banderas y las dos nacen sin almacenamiento ni picking.
    [Fact]
    public async Task HandlingIsNeverAnAllocationOrPutawayCandidate()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var handling = await ScalarAsync<Guid>(f.Database, "SELECT handling_location_id FROM wms.warehouses WHERE id = @w", ("w", f.WarehouseId));
        var zone = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/warehouses/{f.WarehouseId}/locations",
            new LocationRequest(null, "PK", "Zone", "Storage", false, false, null, null, null, 0, null),
            Ct);
        zone.EnsureSuccessStatusCode();
        var packingResponse = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/warehouses/{f.WarehouseId}/locations",
            new LocationRequest((await zone.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id, "PACK-1", "Bin", "Packing", false, false, null, null, null, 0, null),
            Ct);
        packingResponse.EnsureSuccessStatusCode();
        var packing = (await packingResponse.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
        await f.StockAsync(handling, 4);
        await f.StockAsync(packing, 6);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        var dto = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal("Short", dto.Status);
        Assert.Equal(0m, dto.QuantityAllocated);
        Assert.Empty(dto.Lines.Single().Allocations);
        Assert.Equal(0m, await f.ReservedAtAsync(handling));
        Assert.Equal(0m, await f.ReservedAtAsync(packing));

        await using var scope = f.Factory.Services.CreateAsyncScope();
        var candidates = await scope.ServiceProvider.GetRequiredService<IPutawayCandidateReader>().FindAsync(
            OutboundFixture.Tenant, f.WarehouseId, f.Setup.OwnerId, f.Variant, null, [], null, Ct);
        Assert.Contains(candidates, candidate => candidate.Id.Value == f.Bin);
        Assert.DoesNotContain(candidates, candidate => candidate.Id.Value == handling || candidate.Id.Value == packing);
    }

    [Fact]
    public async Task AllocationSkipsExpiredLotsAndLeavesTheRestShort()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SetTrackingAsync(f.Manager, f.Variant, "Lot", tracksExpiry: true);
        var expired = await CreateLotWithExpiryAsync(f, "OLD", new DateOnly(2020, 1, 1));
        var valid = await CreateLotWithExpiryAsync(f, "OK", new DateOnly(2099, 1, 1));
        await f.StockAsync(f.Bin, 3, lot: expired);
        await f.StockAsync(f.Bin, 4, lot: valid);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        var dto = await f.AllocateAsync(released.Id, released.Version);

        var line = dto.Lines.Single();
        Assert.Equal([("OK", 4m)], line.Allocations.Select(a => (a.LotCode!, a.Quantity)));
        Assert.Equal(1m, line.QuantityShort);
        Assert.Equal(0m, await f.ReservedAtAsync(f.Bin, lot: expired));
    }

    [Fact]
    public async Task CancelReleasesEveryAllocation()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 3);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);
        var allocated = await f.AllocateAsync(released.Id, released.Version);

        var response = await f.CancelRawAsync(allocated.Id, allocated.Version, "Se anuló el pago");
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var cancelled = (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!;

        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal("Se anuló el pago", cancelled.CancelReason);
        Assert.Empty(cancelled.AllowedActions);
        Assert.Equal(0m, cancelled.QuantityShort);
        Assert.Equal(0m, await f.TotalReservedAsync());
        Assert.Equal("Released:3", await f.ReservationsAsync(order.Id, located: true));
        Assert.Equal("Released:5,Released:2", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal("Released", await f.StateOfAsync(order.Id));

        // Cancelar otra vez es idempotente y no deja otra auditoría.
        var again = await f.CancelRawAsync(allocated.Id, allocated.Version + 5);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.cancelled", allocated.Id.ToString()));
    }

    [Fact]
    public async Task CancelNeedsAReasonAndTheOrderStaysOpen()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        var response = await f.CancelRawAsync(released.Id, released.Version, reason: "  ");

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        Assert.Equal("Pending", (await f.GetAsync(released.Id)).Status);
    }

    [Fact]
    public async Task OutboundActionsAreAuditedAtomically()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 5);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);
        var allocated = await f.AllocateAsync(released.Id, released.Version);
        var response = await f.CancelRawAsync(allocated.Id, allocated.Version);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));

        var id = released.Id.ToString();
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.released", id));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.allocated", id));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.cancelled", id));
    }

    [Fact]
    public async Task AnUnknownOutboundOrderIs404()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var get = await f.Manager.GetAsync($"{f.Url}/outbound-orders/{Guid.CreateVersion7()}", Ct);
        var allocate = await f.AllocateRawAsync(Guid.CreateVersion7(), 1);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal("wms.outbound.not_found", await CodeOfAsync(get));
        Assert.Equal(HttpStatusCode.NotFound, allocate.StatusCode);
    }

    private static async Task<Guid> CreateLotWithExpiryAsync(OutboundFixture f, string code, DateOnly expiresOn)
    {
        var id = await WmsLedgerSeeding.CreateLotAsync(f.Factory, f.Setup, f.Variant, code);
        await ExecuteAsync(f.Database, "UPDATE wms.lots SET expiration_date = @e WHERE id = @id", ("e", expiresOn), ("id", id));
        return id;
    }

    private static Task SetTrackingAsync(HttpClient manager, Guid variantId, string tracking, bool tracksExpiry) =>
        WmsLedgerSeeding.SetTrackingAsync(manager, variantId, tracking, tracksExpiry);
}
