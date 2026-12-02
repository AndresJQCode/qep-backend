using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.CrossDockTaskTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T8 §5.5 y §5.6 contra el esquema migrado y el ledger real: lo que el cierre de un <c>CrossDock</c> le hace al pedido.</summary>
public sealed class CrossDockClosingTests
{
    /// <summary>Los <c>Putaway</c> de devolución del pedido desde el muelle: estado y cantidad de cada línea, con el estado de la tarea.</summary>
    internal static Task<string> ReturnsFromDockAsync(CrossDockFixture f, Guid outboundId) =>
        ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT coalesce(string_agg(l.stock_status || '|' || trim_scale(l.quantity_planned)::text || '|' || t.status, ',' ORDER BY t.number), '')
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Putaway' AND t.source_type = 'OutboundOrder' AND t.source_id = @s AND l.from_location_id = @d AND l.handling_unit_id IS NULL
            """,
            ("s", outboundId),
            ("d", f.Outbound.Setup.Receiving));

    /// <summary>§5.5: <c>asignado por ubicación + demanda restante = pedido − renunciado</c>, y lo reservado en los saldos es lo asignado.</summary>
    internal static async Task AssertInvariantAsync(CrossDockFixture f, OutboundOrderDto order)
    {
        var now = await f.Outbound.GetAsync(order.Id);
        var rows = await ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT trim_scale(coalesce(sum(quantity) FILTER (WHERE location_id IS NOT NULL), 0))::text || '|'
                   || trim_scale(coalesce(sum(quantity) FILTER (WHERE location_id IS NULL), 0))::text
            FROM wms.reservations WHERE demand_id = @d AND status = 'Open'
            """,
            ("d", order.OrderId));
        var (located, demand) = (
            decimal.Parse(rows.Split('|')[0], System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(rows.Split('|')[1], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(now.QuantityRequested - now.Lines.Sum(line => line.QuantityWaived), located + demand);
        Assert.Equal(now.QuantityShort, demand);
        Assert.Equal(located, await f.Outbound.TotalReservedAsync());
    }

    [Fact]
    public async Task ClosingTheCrossDockCountsItAsPickedAndCreatesThePack()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;

        await OkAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing));

        var picked = await f.Outbound.GetAsync(order.Id);
        Assert.Equal(("Picked", 5m, 0m, 5m), (picked.Status, picked.QuantityAllocated, picked.QuantityAwaiting, picked.Lines[0].QuantityPicked));
        Assert.Equal(("Ready", 1), Assert.Single(await PacksAsync(f.Outbound, order.Id)) is var pack ? (pack.Status, pack.Lines) : default);
        Assert.Equal(string.Empty, await ReturnsFromDockAsync(f, order.Id));
    }

    [Fact]
    public async Task ACrossDockAddsLinesToAnOpenPack()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        // Un Pack abierto con un faltante de 2: el pedido vuelve a Short con el Pack en curso.
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f.Outbound, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Outbound.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        await OkAsync(await OutboundPickingApiTests.ShortRawAsync(packer, packed, 0, 3, "PackShort"));
        Assert.Equal("Short", (await f.Outbound.GetAsync(allocated.Id)).Status);
        await f.ReceiveAsync(2m);
        var (_, client) = await SeedMemberAsync(f.Outbound.Factory, SecondOperatorSubject, WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform);
        using var _c = client;
        var task = await NextCrossDockAsync(f, client);

        await OkAsync(await ConfirmRawAsync(client, task, 2m, f.Outbound.Packing));

        Assert.Equal(("InProgress", 2), Assert.Single(await PacksAsync(f.Outbound, allocated.Id)) is var open ? (open.Status, open.Lines) : default);
        Assert.Equal(("Picked", 5m), (await f.Outbound.GetAsync(allocated.Id)) is var dto ? (dto.Status, dto.Lines[0].QuantityPicked) : default);
    }

    // §5.5 pasos 4 a 6: lo confirmado cuenta, lo que no estaba se suelta y se pide a otro lado; el muelle lo verifica un Count, sin Putaway.
    [Fact]
    public async Task AShortCrossDockReleasesCountsTheDockAndReallocates()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        await f.Outbound.StockAsync(f.Outbound.Bin, 2m);
        await OkAsync(await ConfirmRawAsync(client, task, 2m, f.Outbound.Packing));

        await OkAsync(await ShortRawAsync(client, task, 0m));

        Assert.Equal(1L, await CountTasksOfAsync(f.Outbound, f.Outbound.Setup.Receiving));
        Assert.Equal(1L, await ScalarAsync<long>(f.Outbound.Database, "SELECT count(*) FROM wms.incidents WHERE type = 'ShortMove'"));
        Assert.Equal(string.Empty, await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal(
            (0m, 2m, 2m),
            (await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving), await f.Outbound.ReservedAtAsync(f.Outbound.Packing),
             await f.Outbound.ReservedAtAsync(f.Outbound.Bin)));
        var dto = await f.Outbound.GetAsync(order.Id);
        Assert.Equal(
            ("Short", 4m, 0m, 1m, 2m),
            (dto.Status, dto.QuantityAllocated, dto.QuantityAwaiting, dto.QuantityShort, dto.Lines[0].QuantityPicked));
        Assert.Contains(await PicksAsync(f.Outbound, order.Id), pick => pick.Status == "Ready");
        await AssertInvariantAsync(f, order);
    }

    // §5.6: la mercancía sigue en el muelle. También si algo ya viajó (DA-35 deja la línea Short, pero con el motivo de la cancelación).
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task CancellingTheCrossDockReturnsTheDockStockWithAPutaway(int moved)
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        if (moved > 0)
        {
            await OkAsync(await ConfirmRawAsync(client, task, moved, f.Outbound.Packing));
        }

        var version = (await GetAsync(f.Outbound.Manager, task.Id)).Version;
        await ActionAsync(f.Outbound.Manager, task.Id, "cancel", new { reason = "El cliente espera", version });

        Assert.Equal($"Available|{5 - moved}|Ready", await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal((0m, (decimal)moved), (await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving), await f.Outbound.ReservedAtAsync(f.Outbound.Packing)));
        var dto = await f.Outbound.GetAsync(order.Id);
        // El muelle no es candidato (D-3): sin otro stock queda corto.
        Assert.Equal(("Short", 0m, 5m - moved), (dto.Status, dto.QuantityAwaiting, dto.QuantityShort));
        await AssertInvariantAsync(f, order);
    }

    [Fact]
    public async Task TheOrderInvariantHoldsThroughCrossDock()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await f.Outbound.StockAsync(f.Outbound.Bin, 2m);
        var order = await f.ShortOrderAsync(6m);
        await AssertInvariantAsync(f, order);

        await f.ReceiveAsync(4m);
        await AssertInvariantAsync(f, order);

        var (_, client) = await SeedPickerAsync(f.Outbound);
        using var _c = client;
        var pick = await NextAsync(client, f.Outbound.WarehouseId);
        await OkAsync(await TakeRawAsync(client, pick, 0, 2));
        await OkAsync(await DeliverRawAsync(client, pick, f.Outbound.Packing));
        // Lo recogido llegó y lo cruzado no: el pedido sigue en picking y sin Pack.
        Assert.Equal("Picking", (await f.Outbound.GetAsync(order.Id)).Status);
        Assert.Empty(await PacksAsync(f.Outbound, order.Id));

        var task = await NextCrossDockAsync(f, client);
        await OkAsync(await ConfirmRawAsync(client, task, 1m, f.Outbound.Packing));
        await AssertInvariantAsync(f, order);
        await OkAsync(await ConfirmRawAsync(client, task, 3m, f.Outbound.Packing));
        await AssertInvariantAsync(f, order);

        Assert.Equal("Picked", (await f.Outbound.GetAsync(order.Id)).Status);
        Assert.Single(await PacksAsync(f.Outbound, order.Id));
    }

    // Plan V-9: mientras un CrossDock va por la mitad, lo que ya dejó en la estación no cuenta como entregado; el Pack lo recibe al cerrar, o un
    // faltante de empaque soltaría más de lo entregado.
    [Fact]
    public async Task APartlyConfirmedCrossDockReachesTheOpenPackOnlyWhenItCloses()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f.Outbound, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Outbound.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 2));
        await OkAsync(await OutboundPickingApiTests.ShortRawAsync(packer, packed, 0, 2, "PackShort"));
        await f.ReceiveAsync(2m);
        await f.Outbound.StockAsync(f.Outbound.Bin, 1m);
        var current = await f.Outbound.GetAsync(allocated.Id);
        await f.Outbound.AllocateAsync(current.Id, current.Version);
        var (_, client) = await SeedPickerAsync(f.Outbound, SecondOperatorSubject);
        using var _c = client;
        var pick = await NextAsync(client, f.Outbound.WarehouseId);
        Assert.Equal("Pick", pick.Type);
        await OkAsync(await TakeRawAsync(client, pick, 0, 1));
        var (_, dockHand) = await SeedMemberAsync(
            f.Outbound.Factory, "01900000-0000-7000-8000-000000000016", WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform);
        using var _d = dockHand;
        var task = await NextCrossDockAsync(f, dockHand);
        await OkAsync(await ConfirmRawAsync(dockHand, task, 1m, f.Outbound.Packing));

        // Entregar el Pick sincroniza el Pack: sólo con lo que ya cuenta como entregado.
        await OkAsync(await DeliverRawAsync(client, pick, f.Outbound.Packing));
        Assert.Equal(0m, await PlannedOfSecondLinesAsync());

        await OkAsync(await ConfirmRawAsync(dockHand, task, 1m, f.Outbound.Packing));
        Assert.Equal(3m, await PlannedOfSecondLinesAsync());
        await AssertInvariantAsync(f, allocated);

        Task<decimal> PlannedOfSecondLinesAsync() =>
            ScalarAsync<decimal>(
                f.Outbound.Database,
                "SELECT coalesce(sum(quantity_planned), 0) FROM wms.task_lines WHERE task_id = @t AND position > (SELECT min(position) FROM wms.task_lines WHERE task_id = @t)",
                ("t", pack.Id));
    }
}
