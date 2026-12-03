using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Las correcciones de la revisión del bloque T7a (empaque), contra el esquema migrado y el ledger real.</summary>
public sealed class OutboundPackingReviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> ResolveAcceptAsync(OutboundFixture f, HttpResponseMessage blocked)
    {
        var incidentId = (await ProblemOfAsync(blocked)).GetProperty("incidentId").GetGuid();
        var resolved = await f.Manager.PostAsJsonAsync($"{WmsUrl()}/incidents/{incidentId}/resolve", new { version = 1, resolution = "Accept" }, Ct);
        Assert.True(resolved.IsSuccessStatusCode, await BodyAsync(resolved));
        return incidentId;
    }

    // Revisión T7a #1 (spec §5.5): con el pedido que ya no es preparable (anulado en Quotations), Accept deja pasar finish; Quotations ignorará
    // el packed. Antes, cada finish creaba otra OrderChanged y el Pack se trababa.
    [Fact]
    public async Task AcceptingOrderChangedOfAnUnpreparableOrderLetsFinishPass()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, pack, packer, _) = await PackedAsync(f, 5);
        using var _p = packer;
        f.Orders.Update(order.Id, current => current with { Version = current.Version + 1, Status = WmsOrderStatus.Cancelled });
        await ResolveAcceptAsync(f, await FinishRawAsync(packer, pack));

        await OkAsync(await FinishRawAsync(packer, pack));

        Assert.Equal("Packed", (await f.GetAsync(allocated.Id)).Status);
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.incidents WHERE type = 'OrderChanged'"));
    }

    // Revisión T7a #2 (D-12): un pedido que no está Picked (repick en curso o esperando stock tras un PackShort) no se puede terminar: canFinish
    // lo dice antes y finish responde 422 sin cerrar nada.
    [Fact]
    public async Task FinishWhileTheOrderIsNotPickedIsBlocked()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        // Sin stock en la bodega: el faltante no se re-asigna y el pedido espera stock (Short).
        var shorted = await OkAsync(await ShortRawAsync(packer, closed, 0, 3, "PackShort"));
        Assert.Equal("Short", (await f.GetAsync(allocated.Id)).Status);

        Assert.False(shorted.CanFinish);
        Assert.Contains(Modules.Wms.Domain.WmsErrorCodes.OutboundInvalidTransition, shorted.FinishBlockers!);
        var response = await FinishRawAsync(packer, shorted);

        Assert.Equal(Modules.Wms.Domain.WmsErrorCodes.OutboundInvalidTransition, await CodeOfAsync(response));
        Assert.Equal("InProgress", (await GetAsync(f.Manager, pack.Id)).Status);
        Assert.Equal("Short", (await f.GetAsync(allocated.Id)).Status);
    }

    // Revisión T7a #4 (plan V-2 «salvo por cancelación»): cancelar la única línea de un Pack lo cierra, y el pedido, que sigue Picked con su
    // mercancía suelta en la estación, recibe otro Pack que la cubre.
    [Fact]
    public async Task CancellingThePackLastLineClosesItAndAnotherPackCoversTheStation()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated) = await PickedAsync(f, 5);
        var pack = Assert.Single(await PacksAsync(f, allocated.Id));
        var task = await GetAsync(f.Manager, pack.Id);

        var response = await f.Manager.PostAsJsonAsync(
            $"{TasksUrl()}/{pack.Id}/lines/{task.Lines[0].Id}/cancel", new { reason = "Línea mal armada", version = task.Version }, Ct);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var packs = await PacksAsync(f, allocated.Id);
        Assert.Equal(2, packs.Count);
        Assert.Equal(("Cancelled", "Ready"), (packs[0].Status, packs[1].Status));
        Assert.Equal(1, packs[1].Lines);
    }

    // Revisión T7a #4: cancelar una línea con algo empacado la deja Short y el Pack sigue abierto (terminar es de finish); lo suelto que quedó
    // sin línea vuelve a tener una.
    [Fact]
    public async Task CancellingAPartlyPackedLineKeepsThePackAndCoversTheRest()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        var task = await GetAsync(f.Manager, pack.Id);

        var response = await f.Manager.PostAsJsonAsync(
            $"{TasksUrl()}/{pack.Id}/lines/{task.Lines[0].Id}/cancel", new { reason = "Se reparte en otra línea", version = task.Version }, Ct);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        var refreshed = await GetAsync(f.Manager, pack.Id);
        Assert.Equal("InProgress", refreshed.Status);
        Assert.Equal(("Short", "Open", 2m), (refreshed.Lines[0].LineStatus, refreshed.Lines[1].LineStatus, refreshed.Lines[1].QuantityRemaining));
        Assert.Single(await PacksAsync(f, allocated.Id));
    }

    // Revisión T7a #6: dos líneas del pedido con la misma variante en la misma estación. El planificador las cubre con una sola línea del Pack
    // por clave (ubicación, variante, lote); empacar mueve las filas de las dos y terminar reparte lo empacado por línea del pedido.
    [Fact]
    public async Task TwoOrderLinesOfTheSameVariantArePackedAndCountedApart()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 5);
        var order = await f.ReservedOrderAsync([f.Line(2), f.Line(3)]);
        var released = await f.ReleaseAsync(order.Id);
        await f.AllocateAsync(released.Id, released.Version);
        var (_, picker) = await SeedPickerAsync(f);
        using (picker)
        {
            var pick = await NextAsync(picker, f.WarehouseId);
            foreach (var index in Enumerable.Range(0, pick.Lines.Count))
            {
                pick = await OkAsync(await TakeRawAsync(picker, pick, index, pick.Lines[index].QuantityPlanned));
            }

            await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        }

        var (_, packer) = await SeedPackerAsync(f);
        using var _p = packer;
        var pack = await NextAsync(packer, f.WarehouseId);
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var current = opened;
        foreach (var index in Enumerable.Range(0, opened.Lines.Count))
        {
            current = await OkAsync(await PackRawAsync(packer, current, index, box, current.Lines[index].QuantityRemaining));
        }

        current = await OkAsync(await CloseBoxRawAsync(packer, current, box));
        await OkAsync(await FinishRawAsync(packer, current));

        var outbound = await f.GetAsync(released.Id);
        Assert.Equal("Packed", outbound.Status);
        Assert.Equal([2m, 3m], outbound.Lines.OrderBy(line => line.Position).Select(line => line.QuantityPacked));
    }

    // Revisión T7a #8 (regla 3 de §16.2): reversar el movimiento Pack que llenó una placa Active la deja vacía y se cierra en la misma
    // transacción.
    [Fact]
    public async Task ReversingThePackThatFilledAnActiveBoxClosesIt()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, _, packer, box) = await PackedAsync(f, 5);
        using var _p = packer;
        Assert.Equal("Active", await ScalarAsync<string>(f.Database, "SELECT status FROM wms.handling_units WHERE id = @u", ("u", box)));
        // Con la reserva adentro el reverso no pasa (wms.stock.reserved): se cancela el pedido, que la suelta con la placa, y queda la mercancía.
        var outbound = await f.GetAsync(Assert.Single(await ScalarListAsync(f)));
        Assert.True((await f.CancelRawAsync(outbound.Id, outbound.Version)).IsSuccessStatusCode);
        var movement = await ScalarAsync<Guid>(f.Database, "SELECT id FROM wms.stock_movements WHERE reason = 'Pack'");

        var request = new HttpRequestMessage(HttpMethod.Post, $"{WmsUrl()}/stock/movements/{movement}/reverse")
        {
            Content = JsonContent.Create(new { note = "Empacado por error" }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await f.Manager.SendAsync(request, Ct);

        Assert.True(response.StatusCode == System.Net.HttpStatusCode.Created, await BodyAsync(response));
        Assert.Equal("Closed", await ScalarAsync<string>(f.Database, "SELECT status FROM wms.handling_units WHERE id = @u", ("u", box)));
    }

    // Revisión T7a #7 (regla de wms.md, la sonda de usuarios): quien abrió una placa, terminó un empaque o despachó un pedido sigue nombrado.
    [Theory]
    [InlineData("UPDATE wms.handling_units SET created_by = @m")]
    [InlineData("UPDATE wms.outbound_orders SET packed_by = @m")]
    [InlineData("UPDATE wms.outbound_orders SET shipped_by = @m")]
    public async Task APackerOrShipperRetainsTheUser(string stamp)
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, _, packer, _) = await PackedAsync(f, 5);
        packer.Dispose();
        const string Subject = "01900000-0000-7000-8000-00000000000a";
        var (member, client) = await SeedMemberAsync(f.Factory, Subject, WmsPermissions.DocumentRead);
        client.Dispose();
        Assert.False(await HasReferencesAsync(f, Guid.Parse(Subject)));

        await ExecuteAsync(f.Database, stamp, ("m", member));

        Assert.True(await HasReferencesAsync(f, Guid.Parse(Subject)));
    }

    private static async Task<IReadOnlyList<Guid>> ScalarListAsync(OutboundFixture f) =>
        [await ScalarAsync<Guid>(f.Database, "SELECT id FROM wms.outbound_orders")];

    private static async Task<bool> HasReferencesAsync(OutboundFixture f, Guid userId)
    {
        await using var scope = f.Factory.Services.CreateAsyncScope();
        var probe = Assert.Single(scope.ServiceProvider.GetServices<IUserReferenceProbe>(), candidate => candidate.Source == "wms");
        return await probe.HasReferencesAsync(userId, Ct);
    }
}
