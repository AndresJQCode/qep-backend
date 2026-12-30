using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.5 (D-5) contra el esquema migrado y el ledger real: <c>Adjust</c> de un <c>OrderChanged</c> rehace la foto del pedido de salida
/// con las líneas de Quotations: lo que sobra vuelve por un <c>Putaway</c> desde la estación (la placa se rompe) y lo nuevo se asigna otra vez.</summary>
public sealed class OutboundAdjustApiTests
{
    [Fact]
    public async Task AdjustRebuildsTheSnapshotAndReturnsTheExcess()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var variantB = await CreateVariantAsync(f.Factory, "V2", null, [12]);
        await f.StockAsync(f.Bin, 4, variantB);
        var (order, allocated, pack, packer, box) = await PackedAsync(f, 5);
        using var _p = packer;
        var newLine = Guid.CreateVersion7();
        // En Quotations: la línea baja de 5 a 3 y aparece una nueva de 2 de B.
        f.Orders.Update(order.Id, current => current with
        {
            Version = current.Version + 1,
            Lines = [.. current.Lines.Select(line => line with { Quantity = 3 }), new WmsOrderLine(newLine, variantB, 2, true)],
        });
        var blocked = await FinishRawAsync(packer, pack);
        var incidentId = (await ProblemOfAsync(blocked)).GetProperty("incidentId").GetGuid();

        var resolved = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incidentId}/resolve", new { version = 1, resolution = "Adjust" }, TestContext.Current.CancellationToken);

        Assert.True(resolved.IsSuccessStatusCode, await BodyAsync(resolved));
        var outbound = await f.GetAsync(allocated.Id);
        var a = outbound.Lines.Single(line => line.VariantId == f.Variant);
        var b = outbound.Lines.Single(line => line.VariantId == variantB);
        Assert.Equal((3m, 3m, 3m), (a.QuantityRequested, a.QuantityPicked, a.QuantityAllocated));
        Assert.Equal((2m, 0m, 2m), (b.QuantityRequested, b.QuantityPicked, b.QuantityAllocated));
        Assert.Equal(order.Version + 1, await ScalarAsync<long>(f.Database, "SELECT source_version FROM wms.outbound_orders WHERE id = @o", ("o", allocated.Id)));
        Assert.False(outbound.SourceChanged);
        // Lo que sobra de lo empacado ya no es del pedido y vuelve por un Putaway desde la estación, con la placa.
        Assert.Equal((5m, 3m), (await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));
        Assert.Equal(
            $"{f.Packing}|{box}|2",
            await ScalarAsync<string>(
                f.Database,
                """
                SELECT l.from_location_id::text || '|' || l.handling_unit_id::text || '|' || trim_scale(l.quantity_planned)::text
                FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
                WHERE t.type = 'Putaway' AND t.source_type = 'OutboundOrder' AND t.source_id = @s
                """,
                ("s", allocated.Id)));
        Assert.Equal(3m, await f.TotalReservedAsync());
        // Lo nuevo se pidió en el bin: un Pick lo trae al mismo Pack.
        Assert.Equal(2m, await f.ReservedAtAsync(f.Bin, variantB));
        Assert.Contains(await PicksAsync(f, allocated.Id), pick => pick.Status == "Ready");
        Assert.Equal(
            ("Resolved", "Adjust"),
            (await ScalarAsync<string>(f.Database, "SELECT status FROM wms.incidents WHERE id = @i", ("i", incidentId)),
             await ScalarAsync<string>(f.Database, "SELECT resolution FROM wms.incidents WHERE id = @i", ("i", incidentId))));
        Assert.Equal("InProgress", (await Tasks.TaskApiSupport.GetAsync(f.Manager, pack.Id)).Status);
    }

    // Tarjeta 945: la línea que sube todavía tiene demanda abierta (un faltante sin reponer): Adjust suma a ésa en vez de abrir otra.
    [Fact]
    public async Task AdjustRaisesALineWithOpenDemand()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, _, pack, packer, _) = await PackedAsync(f, 5);
        using var _p = packer;
        f.Orders.Update(order.Id, current => current with
        {
            Version = current.Version + 1,
            Lines = [.. current.Lines.Select(line => line with { Quantity = 7 })],
        });
        var incidentId = (await ProblemOfAsync(await FinishRawAsync(packer, pack))).GetProperty("incidentId").GetGuid();
        // El faltante sin reponer, por el puerto: finish sólo crea la novedad con todo empacado.
        await using (var scope = f.Factory.Services.CreateAsyncScope())
        {
            var demands = scope.ServiceProvider.GetRequiredService<IDemandReservations>();
            await demands.OpenAsync(
                new DemandLine(
                    Guid.Parse(TenantId), f.Setup.OwnerId, f.Variant, 1, InventoryDocumentTypes.Order, order.Id, order.Lines[0].LineId),
                f.WarehouseId,
                TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var resolved = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incidentId}/resolve", new { version = 1, resolution = "Adjust" }, TestContext.Current.CancellationToken);

        Assert.True(resolved.IsSuccessStatusCode, await BodyAsync(resolved));
        // Una sola abierta: lo que ya faltaba más lo que subió.
        Assert.Equal(
            "3",
            await ScalarAsync<string>(
                f.Database,
                """
                SELECT coalesce(string_agg(trim_scale(quantity)::text, ','), '')
                FROM wms.reservations WHERE demand_id = @d AND status = 'Open' AND location_id IS NULL
                """,
                ("d", order.Id)));
    }

    // Revisión final T7 G1: lo que el Adjust suelta dentro de una placa queda libre en ella hasta que su Putaway de devolución lo saque. Mientras
    // tanto finish no deja terminar (el Stage se llevaría lo libre al carril y el Putaway quedaría apuntando a un saldo en cero); después de la
    // devolución, el alistamiento lleva sólo lo del pedido y el despacho deja la placa en cero y cerrada.
    [Fact]
    public async Task AdjustedBoxIsFinishedStagedAndDispatchedOnlyAfterItsReturn()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var lane = await OutboundStagingApiTests.LaneAsync(f);
        var (order, allocated, pack, packer, box) = await PackedAsync(f, 5);
        using var _p = packer;
        f.Orders.Update(order.Id, current => current with
        {
            Version = current.Version + 1,
            Lines = [.. current.Lines.Select(line => line with { Quantity = 3 })],
        });
        var incidentId = (await ProblemOfAsync(await FinishRawAsync(packer, pack))).GetProperty("incidentId").GetGuid();
        var resolved = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incidentId}/resolve", new { version = 1, resolution = "Adjust" }, TestContext.Current.CancellationToken);
        Assert.True(resolved.IsSuccessStatusCode, await BodyAsync(resolved));
        Assert.Equal((5m, 3m), (await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));

        // La devolución sigue pendiente: lo libre de la placa no se termina.
        var current = await Tasks.TaskApiSupport.GetAsync(packer, pack.Id);
        Assert.False(current.CanFinish);
        Assert.Contains("wms.outbound.invalid_transition", current.FinishBlockers!);
        Assert.Equal("wms.outbound.invalid_transition", await CodeOfAsync(await FinishRawAsync(packer, pack)));

        await OutboundReturnsApiTests.ConfirmReturnAsync(f, box);
        Assert.Equal((3m, 3m), (await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));
        await OkAsync(await FinishRawAsync(packer, pack));

        var stage = await NextAsync(packer, f.WarehouseId);
        Assert.Equal("Stage", stage.Type);
        await OkAsync(await OutboundStagingApiTests.StageRawAsync(packer, stage, box, f.Packing, lane));
        Assert.Equal(3m, await InUnitAsync(f, box));

        var (_, dispatcher) = await OutboundDispatchApiTests.SeedDispatcherAsync(f);
        using var _d = dispatcher;
        var staged = await f.GetAsync(allocated.Id);
        var dispatched = await OutboundDispatchApiTests.DispatchRawAsync(f, dispatcher, allocated.Id, staged.Version, [box]);
        Assert.True(dispatched.IsSuccessStatusCode, await BodyAsync(dispatched));
        Assert.Equal(
            (0m, "Closed"),
            (await InUnitAsync(f, box), await ScalarAsync<string>(f.Database, "SELECT status FROM wms.handling_units WHERE id = @u", ("u", box))));
        Assert.Equal(0m, await f.TotalReservedAsync());
    }
}
