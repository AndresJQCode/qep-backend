using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundStagingApiTests;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec 2026-12-02 «WMS salidas: totales y conteo de placas» (tarjeta mw2zI6OQ): la ficha del pedido trae <c>quantityTaken</c>,
/// <c>quantityInHand</c>, <c>quantityPicked</c>, <c>quantityPacked</c>, <c>quantityWaived</c> y <c>handlingUnitCount</c>, sumados en el servidor; la
/// lista cuenta las placas con la misma regla y sin una consulta por pedido; lo cancelado vale 0. Contra el esquema migrado y el ledger real.</summary>
public sealed class OutboundTotalsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Cuenta los comandos que el <c>WmsDbContext</c> manda a la base (<c>ConfigureDbContext</c> lo suma a la configuración de la aplicación).</summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        private readonly List<string> _texts = [];

        public IReadOnlyList<string> Texts
        {
            get
            {
                lock (_texts)
                {
                    return [.. _texts];
                }
            }
        }

        public void Clear()
        {
            lock (_texts)
            {
                _texts.Clear();
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            lock (_texts)
            {
                _texts.Add(command.CommandText);
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static async Task<OutboundOrderPageDto> ListAsync(OutboundFixture f) =>
        (await f.Manager.GetFromJsonAsync<OutboundOrderPageDto>($"{f.Url}/outbound-orders?pageSize=200", Ct))!;

    private static async Task<OutboundOrderSummaryDto> RowOfAsync(OutboundFixture f, Guid id) =>
        Assert.Single((await ListAsync(f)).Items, item => item.Id == id);

    /// <summary>Un pedido ya empacado, alistado en un carril y despachado. <paramref name="spareBox"/> abre y cierra antes una placa vacía.</summary>
    private static async Task<(WmsSourceOrder Order, OutboundOrderDto Shipped, IReadOnlyList<Guid> Boxes)> ShippedAsync(
        OutboundFixture f, bool spareBox, params decimal[] quantities)
    {
        var lane = await LaneAsync(f);
        var (_, dispatcher) = await OutboundDispatchApiTests.SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var (order, allocated, pack, packer) = await ClaimedPackAsync(f, quantities.Sum());
        using var _p = packer;
        if (spareBox)
        {
            var (withSpare, spare) = await OpenBoxAsync(packer, pack, f.Packing);
            pack = await OkAsync(await CloseBoxRawAsync(packer, withSpare, spare));
        }

        var boxes = new List<Guid>();
        foreach (var quantity in quantities)
        {
            var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
            var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, quantity));
            pack = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
            boxes.Add(box);
        }

        await OkAsync(await FinishRawAsync(packer, pack));
        var stage = await NextAsync(packer, f.WarehouseId);
        foreach (var box in boxes)
        {
            stage = await OkAsync(await StageRawAsync(packer, stage, box, f.Packing, lane));
        }

        var staged = await f.GetAsync(allocated.Id);
        var response = await OutboundDispatchApiTests.DispatchRawAsync(f, dispatcher, staged.Id, staged.Version, boxes);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (order, (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!, boxes);
    }

    /// <summary>Un segundo pedido empacado y terminado en la misma base: el operario y el empacador de los otros ayudantes ya existen, así que van con
    /// otros sujetos.</summary>
    private static async Task<OutboundOrderDto> FinishedWithOtherPeopleAsync(OutboundFixture f, decimal quantity)
    {
        var (_, allocated) = await AllocatedAsync(f, quantity, quantity);
        var (_, picker) = await SeedPickerAsync(f, "01900000-0000-7000-8000-0000000000a1");
        using var _p = picker;
        var pick = await NextAsync(picker, f.WarehouseId);
        await OkAsync(await TakeRawAsync(picker, pick, 0, quantity));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        var (_, packer) = await Tasks.TaskApiSupport.SeedMemberAsync(
            f.Factory, "01900000-0000-7000-8000-0000000000a2", WmsPermissions.DocumentRead, WmsPermissions.PackPerform);
        using var _k = packer;
        var pack = await NextAsync(packer, f.WarehouseId);
        Assert.Equal("Pack", pack.Type);
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, quantity));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        await OkAsync(await FinishRawAsync(packer, closed));
        return await f.GetAsync(allocated.Id);
    }

    // §8.1: lo tomado, lo que está en la mano y lo entregado de la ficha son la suma de sus líneas, y la lista dice lo mismo.
    [Fact]
    public async Task PartialTakesAndDeliveriesAddUpAcrossLinesAndMatchTheList()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 7);
        var order = await f.ReservedOrderAsync([f.Line(4), f.Line(3)]);
        var released = await f.ReleaseAsync(order.Id);
        await f.AllocateAsync(released.Id, released.Version);
        var (_, picker) = await SeedPickerAsync(f);
        using var _p = picker;
        var pick = await NextAsync(picker, f.WarehouseId);

        await OkAsync(await TakeRawAsync(picker, pick, 0, 2));
        await OkAsync(await TakeRawAsync(picker, pick, 1, 3));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        await OkAsync(await TakeRawAsync(picker, pick, 0, 1));

        var dto = await f.GetAsync(released.Id);
        var row = await RowOfAsync(f, released.Id);
        Assert.Equal(
            (6m, 1m, 5m),
            (dto.Lines.Sum(line => line.QuantityTaken), dto.Lines.Sum(line => line.QuantityInHand), dto.Lines.Sum(line => line.QuantityPicked)));
        Assert.Equal((6m, 1m, 5m), (dto.QuantityTaken, dto.QuantityInHand, dto.QuantityPicked));
        Assert.Equal((dto.QuantityPicked, dto.QuantityInHand), (row.QuantityPicked, row.QuantityInHand));
        Assert.Equal((0m, 0m), (dto.QuantityPacked, dto.QuantityWaived));
    }

    // §8.2: empacando, la placa abierta ya cuenta (ficha y lista) y lo empacado es 0 hasta terminar; al terminar, la vacía sale del conteo.
    [Fact]
    public async Task PackingCountsTheOpenBoxesAndFinishingCountsWhatWasPacked()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        var (withSpare, _) = await OpenBoxAsync(packer, packed, f.Packing);

        var packing = await f.GetAsync(allocated.Id);
        var packingRow = await RowOfAsync(f, allocated.Id);

        Assert.Equal((2, 0m, 5m), (packing.HandlingUnitCount, packing.QuantityPacked, packing.QuantityPicked));
        Assert.Equal((2, 0m), (packingRow.HandlingUnitCount, packingRow.QuantityPacked));

        var rest = await OkAsync(await PackRawAsync(packer, withSpare, 0, box, 2));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, rest, box));
        await OkAsync(await FinishRawAsync(packer, closed));

        var finished = await f.GetAsync(allocated.Id);
        var finishedRow = await RowOfAsync(f, allocated.Id);
        Assert.Equal(("Packed", 1, 5m), (finished.Status, finished.HandlingUnitCount, finished.QuantityPacked));
        Assert.Equal((1, 5m), (finishedRow.HandlingUnitCount, finishedRow.QuantityPacked));
    }

    // §8.3: despachado, cuenta las placas que salieron (las de las reservas consumidas), no la vacía que se cerró antes; igual que el evento.
    [Fact]
    public async Task ADispatchedOrderCountsTheBoxesThatLeftAndNotTheEmptyOneClosedBefore()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var (_, shipped, boxes) = await ShippedAsync(f, spareBox: true, 2, 3);

        Assert.Equal(2, boxes.Count);
        Assert.Equal(("Shipped", 2), (shipped.Status, shipped.HandlingUnitCount));
        Assert.Empty(shipped.HandlingUnits!);
        var read = await f.GetAsync(shipped.Id);
        Assert.Equal(2, read.HandlingUnitCount);
        Assert.Equal(2, (await RowOfAsync(f, shipped.Id)).HandlingUnitCount);
        var payload = await ScalarAsync<string>(
            f.Database, "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'wms.shipment.dispatched.v1'");
        using var json = JsonDocument.Parse(payload);
        Assert.Equal(2, json.RootElement.GetProperty("handlingUnitCount").GetInt32());
        Assert.Equal(
            3L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.handling_units WHERE source_id = @o AND status = 'Closed'", ("o", shipped.Id)));
    }

    // §8.4: accept-short renuncia a lo que falta y la igualdad del pedido cierra con el campo nuevo.
    [Fact]
    public async Task AcceptShortWaivedClosesTheEqualityOfTheOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var settings = await f.Manager.PutAsJsonAsync($"{f.Url}/settings/dispatch", new { partialDispatchEnabled = true, version = 0 }, Ct);
        Assert.True(settings.IsSuccessStatusCode, await BodyAsync(settings));
        var (_, allocated, pick, picker) = await ClaimedPickAsync(f, quantity: 5, stock: 3);
        using var _p = picker;
        await OkAsync(await TakeRawAsync(picker, pick, 0, 3));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        var outbound = await f.GetAsync(allocated.Id);

        var response = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/outbound-orders/{outbound.Id}/accept-short", new { version = outbound.Version, note = "El cliente acepta lo que hay" }, Ct);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var accepted = (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!;
        Assert.Equal(2m, accepted.QuantityWaived);
        Assert.Equal(
            accepted.QuantityRequested,
            accepted.QuantityAllocated + accepted.QuantityAwaiting + accepted.QuantityShort + accepted.QuantityWaived);
        Assert.Equal((3m, 3m), (accepted.QuantityTaken, accepted.QuantityPicked));
        Assert.Equal(accepted.QuantityWaived, (await f.GetAsync(accepted.Id)).QuantityWaived);
    }

    // §8.5 (línea): una línea que el Adjust cancela no suma a ningún total.
    [Fact]
    public async Task ALineCancelledByAdjustAddsNothingToTheTotals()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 5);
        var order = await f.ReservedOrderAsync([f.Line(2), f.Line(3)]);
        var released = await f.ReleaseAsync(order.Id);
        await f.AllocateAsync(released.Id, released.Version);
        var (_, picker) = await SeedPickerAsync(f);
        using var _p = picker;
        var pick = await NextAsync(picker, f.WarehouseId);
        await OkAsync(await TakeRawAsync(picker, pick, 0, 2));
        await OkAsync(await TakeRawAsync(picker, pick, 1, 3));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        var (_, packer) = await SeedPackerAsync(f);
        using var _k = packer;
        var pack = await NextAsync(packer, f.WarehouseId);
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        // Las dos líneas del pedido son de la misma variante y bin: el Pack las junta en una sola línea de tarea.
        var first = await OkAsync(await PackRawAsync(packer, opened, 0, box, 5));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, first, box));
        f.Orders.Update(order.Id, current => current with { Version = current.Version + 1, Lines = [current.Lines[0]] });
        var incidentId = (await ProblemOfAsync(await FinishRawAsync(packer, closed))).GetProperty("incidentId").GetGuid();
        var resolved = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incidentId}/resolve", new { version = 1, resolution = "Adjust" }, Ct);
        Assert.True(resolved.IsSuccessStatusCode, await BodyAsync(resolved));

        var dto = await f.GetAsync(released.Id);
        var row = await RowOfAsync(f, released.Id);

        var active = dto.Lines.Where(line => line.LineStatus != "Cancelled").ToList();
        Assert.Equal(["Cancelled"], dto.Lines.Where(line => line.LineStatus == "Cancelled").Select(line => line.LineStatus));
        Assert.All(dto.Lines.Where(line => line.LineStatus == "Cancelled"), line => Assert.Equal((0m, 0m, 0m, 0m), (line.QuantityTaken, line.QuantityInHand, line.QuantityPicked, line.QuantityPacked)));
        Assert.Equal(
            (active.Sum(line => line.QuantityTaken), active.Sum(line => line.QuantityInHand), active.Sum(line => line.QuantityPicked), active.Sum(line => line.QuantityPacked), active.Sum(line => line.QuantityWaived)),
            (dto.QuantityTaken, dto.QuantityInHand, dto.QuantityPicked, dto.QuantityPacked, dto.QuantityWaived));
        Assert.Equal((2m, 2m), (dto.QuantityTaken, dto.QuantityPicked));
        Assert.Equal((dto.QuantityPicked, dto.QuantityInHand, dto.QuantityPacked), (row.QuantityPicked, row.QuantityInHand, row.QuantityPacked));
    }

    // §8.5 (pedido): cancelado después de empacar, lo empacado vale 0 en línea, ficha y lista, y las placas que esperan su devolución cuentan.
    [Fact]
    public async Task AnOrderCancelledAfterPackingShowsZeroPackedEverywhere()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, packer, _) = await FinishedAsync(f, 5);
        using var _p = packer;
        var packed = await f.GetAsync(allocated.Id);
        Assert.Equal((5m, 1), (packed.QuantityPacked, packed.HandlingUnitCount));

        var response = await f.CancelRawAsync(packed.Id, packed.Version);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var cancelled = (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(Ct))!;

        var row = await RowOfAsync(f, packed.Id);
        foreach (var dto in new[] { cancelled, await f.GetAsync(packed.Id) })
        {
            Assert.Equal("Cancelled", dto.Status);
            Assert.Equal((0m, 0m, 0m, 0m, 0m), (dto.QuantityTaken, dto.QuantityInHand, dto.QuantityPicked, dto.QuantityPacked, dto.QuantityWaived));
            Assert.All(dto.Lines, line => Assert.Equal((0m, 0m, 0m, 0m), (line.QuantityTaken, line.QuantityInHand, line.QuantityPicked, line.QuantityPacked)));
            Assert.Equal(1, dto.HandlingUnitCount);
        }

        Assert.Equal((0m, 0m, 0m, 1), (row.QuantityPicked, row.QuantityInHand, row.QuantityPacked, row.HandlingUnitCount));
    }

    // §8.6: cancelado y vuelto a liberar comparten OrderId y OrderLineId; el cancelado no puede mostrar lo que el operario lleva para el nuevo.
    [Fact]
    public async Task ACancelledOrderDoesNotShowWhatItsReplacementHasInHand()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 5);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var first = await f.ReleaseAsync(order.Id);
        var firstAllocated = await f.AllocateAsync(first.Id, first.Version);
        var cancel = await f.CancelRawAsync(first.Id, firstAllocated.Version);
        Assert.True(cancel.IsSuccessStatusCode, await BodyAsync(cancel));
        // Quotations no anuló el pedido: la fila del inventario básico vuelve a Reserved y la demanda se reabre, como al liberar de nuevo.
        await ExecuteAsync(f.Database, "UPDATE wms.document_stock_states SET status = 'Reserved' WHERE document_id = @o", ("o", order.Id));
        await using (var scope = f.Factory.Services.CreateAsyncScope())
        {
            var demand = scope.ServiceProvider.GetRequiredService<IDemandReservations>();
            foreach (var line in order.Lines)
            {
                await demand.OpenAsync(
                    new DemandLine(OutboundFixture.Tenant, f.Setup.OwnerId, line.VariantId, line.Quantity, InventoryDocumentTypes.Order, order.Id, line.LineId),
                    f.WarehouseId,
                    Ct);
            }

            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        var second = await f.ReleaseAsync(order.Id);
        await f.AllocateAsync(second.Id, second.Version);
        var (_, picker) = await SeedPickerAsync(f);
        using var _p = picker;
        var pick = await NextAsync(picker, f.WarehouseId);
        await OkAsync(await TakeRawAsync(picker, pick, 0, 2));

        var cancelled = await f.GetAsync(first.Id);
        var replacement = await f.GetAsync(second.Id);
        var listed = await ListAsync(f);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(("Cancelled", 0m, 0m), (cancelled.Status, cancelled.QuantityInHand, cancelled.QuantityTaken));
        Assert.All(cancelled.Lines, line => Assert.Equal((0m, 0m), (line.QuantityInHand, line.QuantityTaken)));
        Assert.Equal((2m, 2m), (replacement.QuantityInHand, replacement.QuantityTaken));
        Assert.Equal(0m, Assert.Single(listed.Items, item => item.Id == first.Id).QuantityInHand);
        Assert.Equal(2m, Assert.Single(listed.Items, item => item.Id == second.Id).QuantityInHand);
    }

    // §8.7: la lista mezcla pedidos en empaque, empacados, despachados y cancelados con el conteo correcto, y sus consultas no crecen con los pedidos.
    [Fact]
    public async Task TheListMixesStatesWithTheRightCountAndItsQueriesDoNotGrowWithTheOrders()
    {
        var counter = new CommandCounter();
        await using var f = await OutboundFixture.CreateAsync(services => services.ConfigureDbContext<WmsDbContext>(options => options.AddInterceptors(counter)));
        var (_, shipped, _) = await ShippedAsync(f, spareBox: false, 2, 3);
        var (_, cancelledAllocated) = await AllocatedAsync(f, 4, 4);
        var cancel = await f.CancelRawAsync(cancelledAllocated.Id, cancelledAllocated.Version);
        Assert.True(cancel.IsSuccessStatusCode, await BodyAsync(cancel));
        var packedAllocated = await FinishedWithOtherPeopleAsync(f, 4);
        // Un pedido en espera ya en la página chica: la espera del cross-dock (T8 §5.7) es una consulta en lote que sólo se paga si la página
        // trae pedidos que podrían esperar. Sin él, la página grande pagaría una consulta que la chica no y la comparación mediría eso.
        var (_, waitingOne) = await AllocatedAsync(f, 1, 1);

        counter.Clear();
        var before = await ListAsync(f);
        var small = counter.Texts;

        var (_, waitingTwo) = await AllocatedAsync(f, 1, 1);
        var (_, waitingThree) = await AllocatedAsync(f, 1, 1);
        var (_, cancelledLater) = await AllocatedAsync(f, 1, 1);
        Assert.True((await f.CancelRawAsync(cancelledLater.Id, cancelledLater.Version)).IsSuccessStatusCode);
        counter.Clear();
        var after = await ListAsync(f);
        var large = counter.Texts;

        Assert.Equal(4, before.Items.Count);
        Assert.Equal(7, after.Items.Count);
        Assert.Equal(
            (2, 0, 1, 0, 0, 0, 0),
            (Count(after, shipped.Id), Count(after, cancelledAllocated.Id), Count(after, packedAllocated.Id), Count(after, waitingOne.Id),
             Count(after, waitingTwo.Id), Count(after, waitingThree.Id), Count(after, cancelledLater.Id)));
        Assert.True(small.Count > 0, "El interceptor no vio ningún comando.");
        Assert.True(
            small.Count(text => text.Contains("handling_units", StringComparison.Ordinal)) == 1,
            string.Join("\n---\n", small.Select(text => text[..Math.Min(text.Length, 160)])));
        Assert.Equal(1, large.Count(text => text.Contains("wms.handling_units", StringComparison.Ordinal)));
        Assert.Equal(
            small.Count(text => text.Contains("wms.reservations", StringComparison.Ordinal)),
            large.Count(text => text.Contains("wms.reservations", StringComparison.Ordinal)));
    }

    private static int Count(OutboundOrderPageDto page, Guid id) => Assert.Single(page.Items, item => item.Id == id).HandlingUnitCount;

    // §8.7 (tenant): el conteo lleva el tenant en la consulta: un pedido de otro tenant nunca aporta.
    [Fact]
    public async Task TheBatchCountsNeverSeeAnotherTenant()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, shipped, _) = await ShippedAsync(f, spareBox: false, 2, 3);
        var packedAllocated = await FinishedWithOtherPeopleAsync(f, 4);
        var options = new DbContextOptionsBuilder<WmsDbContext>().UseNpgsql(f.Database.GetConnectionString()).Options;
        await using var dbContext = new WmsDbContext(options);
        var units = new HandlingUnitRepository(dbContext);
        var reservations = new OutboundReservations(dbContext);
        var stranger = Guid.CreateVersion7();

        var live = await units.CountLiveBySourceAsync(OutboundFixture.Tenant, HandlingUnitSources.OutboundOrder, [packedAllocated.Id, shipped.Id], Ct);
        var dispatched = await reservations.CountDispatchedUnitsAsync(OutboundFixture.Tenant, [order.Id, packedAllocated.OrderId], Ct);

        Assert.Equal(1, live[packedAllocated.Id]);
        Assert.False(live.ContainsKey(shipped.Id));
        Assert.Equal(2, dispatched[order.Id]);
        Assert.False(dispatched.ContainsKey(packedAllocated.OrderId));
        Assert.Empty(await units.CountLiveBySourceAsync(stranger, HandlingUnitSources.OutboundOrder, [packedAllocated.Id, shipped.Id], Ct));
        Assert.Empty(await reservations.CountDispatchedUnitsAsync(stranger, [order.Id], Ct));
    }

    // §8.8: el contrato de la ficha trae los seis nombres, números y nunca nulos.
    [Fact]
    public async Task TheDetailJsonCarriesTheSixNamesAndNoNulls()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated) = await AllocatedAsync(f, 5, 5);

        var json = await f.Manager.GetFromJsonAsync<JsonElement>($"{f.Url}/outbound-orders/{allocated.Id}", Ct);

        foreach (var name in new[] { "quantityTaken", "quantityInHand", "quantityPicked", "quantityPacked", "quantityWaived", "handlingUnitCount" })
        {
            Assert.True(json.TryGetProperty(name, out var value), name);
            Assert.Equal(JsonValueKind.Number, value.ValueKind);
        }
    }
}
