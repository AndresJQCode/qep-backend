using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Lo que Quotations dice de un pedido ya liberado (spec T5 §5.8, D-9 y D-15): la anulación lo cancela todo y un cambio sólo
/// prende la bandera <c>sourceChanged</c>. Los eventos entran por el mismo aplicador que usa el consumidor, bajo el candado del documento.</summary>
public sealed class OutboundSourceEventsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACancelledEventReleasesEveryAllocationAndTheDemand()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 3);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);
        var allocated = await f.AllocateAsync(released.Id, released.Version);
        Assert.Equal(3m, await f.ReservedAtAsync(f.Bin));

        await f.ApplyEventAsync(
            "quotations.order.cancelled.v1", order.Id, 2, new Dictionary<string, object?> { ["source"] = "Shopify", ["fromPlatform"] = true });

        var dto = await f.GetAsync(allocated.Id);
        Assert.Equal("Cancelled", dto.Status);
        Assert.Equal("El pedido se anuló en Quotations.", dto.CancelReason);
        Assert.Empty(dto.AllowedActions);
        Assert.All(dto.Lines, line => Assert.Equal("Cancelled", line.LineStatus));
        Assert.Equal("Released", await f.StateOfAsync(order.Id));
        Assert.Equal(0m, await f.ReservedAtAsync(f.Bin));
        Assert.Equal(0m, await f.TotalReservedAsync());
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: true));
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.cancelled", allocated.Id.ToString()));
        Assert.Equal(
            "System",
            await ScalarAsync<string>(
                f.Database,
                "SELECT actor_type::text FROM audit.entries WHERE action = 'wms.outbound.cancelled' AND resource_id = @id",
                ("id", allocated.Id.ToString())),
            ignoreCase: true);
    }

    // Tarjeta 606: el pedido en manos de la bodega no se elimina; anulada su salida, deja de bloquear.
    [Fact]
    public async Task AnOrderHandedToTheWarehouseBlocksItsDeletion()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(3)]);
        var released = await f.ReleaseAsync(order.Id);

        Assert.True(await BlocksAsync(f, order.Id));

        var cancelled = await f.CancelRawAsync(released.Id, released.Version);
        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.False(await BlocksAsync(f, order.Id));
    }

    private static async Task<bool> BlocksAsync(OutboundFixture f, Guid orderId)
    {
        await using var scope = f.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOrderDeletionBlockers>()
            .AnyAsync(OutboundFixture.Tenant, orderId, Ct);
    }

    // Tarjeta 606: la red para la carrera entre eliminar y liberar a la bodega: el evento cancela la salida como una anulación.
    [Fact]
    public async Task ADeletedEventCancelsTheOutboundOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 3);
        var order = await f.ReservedOrderAsync([f.Line(3)]);
        var released = await f.ReleaseAsync(order.Id);
        var allocated = await f.AllocateAsync(released.Id, released.Version);
        Assert.Equal(3m, await f.ReservedAtAsync(f.Bin));

        await f.ApplyEventAsync(
            "quotations.order.deleted.v1", order.Id, 2, new Dictionary<string, object?> { ["quotationId"] = null });

        var deleted = await f.GetAsync(allocated.Id);
        Assert.Equal(("Cancelled", "El pedido se eliminó en Quotations."), (deleted.Status, deleted.CancelReason));
        Assert.Equal("Released", await f.StateOfAsync(order.Id));
        Assert.Equal(0m, await f.ReservedAtAsync(f.Bin));
        Assert.Equal(0m, await f.TotalReservedAsync());
    }

    [Fact]
    public async Task ACancelledEventTwiceDoesNothingTheSecondTime()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 3);
        var order = await f.ReservedOrderAsync([f.Line(3)]);
        var released = await f.ReleaseAsync(order.Id);
        await f.AllocateAsync(released.Id, released.Version);
        var extra = new Dictionary<string, object?> { ["source"] = "Shopify" };

        await f.ApplyEventAsync("quotations.order.cancelled.v1", order.Id, 2, extra);
        await f.ApplyEventAsync("quotations.order.cancelled.v1", order.Id, 2, extra);

        Assert.Equal("Cancelled", (await f.GetAsync(released.Id)).Status);
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.cancelled", released.Id.ToString()));
    }

    [Fact]
    public async Task ACancelledEventBeforeTheReleaseWinsTheRace()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);

        await f.ApplyEventAsync("quotations.order.cancelled.v1", order.Id, 2, new Dictionary<string, object?> { ["source"] = "Shopify" });
        var response = await f.ReleaseRawAsync(order.Id);

        Assert.Equal("Released", await f.StateOfAsync(order.Id));
        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("wms.outbound.stock_state_invalid", await CodeOfAsync(response));
        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.outbound_orders"));
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: false));
    }

    [Fact]
    public async Task AnEditedEventFlagsSourceChanged()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 5);
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);
        var allocated = await f.AllocateAsync(released.Id, released.Version);
        Assert.False(allocated.SourceChanged);

        await f.ApplyEventAsync(
            "quotations.order.edited.v1", order.Id, 2, new Dictionary<string, object?> { ["lines"] = OutboundFixture.EventLines(order) });

        var dto = await f.GetAsync(allocated.Id);
        Assert.True(dto.SourceChanged);
        Assert.Equal("Allocated", dto.Status);
        Assert.Equal(5m, dto.QuantityAllocated);
        Assert.Equal(allocated.Version + 1, dto.Version);
        Assert.Equal("HandedToOutbound", await f.StateOfAsync(order.Id));
        Assert.Equal(5m, await f.ReservedAtAsync(f.Bin));
        Assert.Equal(2L, await ScalarAsync<long>(f.Database, "SELECT source_version FROM wms.outbound_orders WHERE id = @id", ("id", allocated.Id)));
    }

    [Fact]
    public async Task AnOlderEditedEventDoesNotFlagSourceChanged()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var order = await f.ReservedOrderAsync([f.Line(5)]);
        var released = await f.ReleaseAsync(order.Id);

        // La versión del pedido en la foto es la 1: un edited de la 1 (o menor) ya estaba reflejado.
        await f.ApplyEventAsync(
            "quotations.order.edited.v1", order.Id, 1, new Dictionary<string, object?> { ["lines"] = OutboundFixture.EventLines(order) });

        Assert.False((await f.GetAsync(released.Id)).SourceChanged);
    }
}
