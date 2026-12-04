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

    // Riesgo T8 #3, pendiente de decisión del owner: lo cruzado entra al muelle Available y el sobrante de la misma recepción Received, en el mismo
    // bin, con la misma variante y el mismo lote. El Count del faltante cuenta sólo la clave Available, pero un conteo ciego del bin no distingue
    // las dos: lo Received que el operario cuente entra a la diferencia de lo Available. La prueba fija el estado de hoy, no lo deseable.
    [Fact]
    [Trait("Kind", "Characterization")]
    public async Task TheDockCountOfACrossDockShortCoversOnlyTheAvailableKeyThoughTheReceivedSurplusSharesTheBinCharacterizesTodayNotTheTarget()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await f.ShortOrderAsync(2m);
        await f.ReceiveAsync(5m);
        var (_, client) = await SeedOperatorAsync(f.Outbound.Factory);
        using var _c = client;
        var task = await NextCrossDockAsync(f, client);

        await OkAsync(await ShortRawAsync(client, task, 0m));

        var dock = f.Outbound.Setup.Receiving;
        Assert.Equal("Available", await ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT string_agg(l.stock_status, ',') FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Count' AND l.from_location_id = @d AND l.variant_id = @v
            """,
            ("d", dock),
            ("v", f.Variant)));
        Assert.Equal("Available|2,Received|3", await ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT string_agg(status || '|' || trim_scale(on_hand)::text, ',' ORDER BY status) FROM wms.stock_balances
            WHERE location_id = @d AND variant_id = @v AND on_hand <> 0
            """,
            ("d", dock),
            ("v", f.Variant)));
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

    // Riesgo T8 #2: dos líneas de la misma variante, un Pack abierto y un CrossDock a medias. Lo que el CrossDock ya dejó en la estación todavía no
    // cuenta como entregado: un faltante de empaque no puede soltarlo (era un 500 por soltar más de lo entregado). La fila cruzada nace en la recepción,
    // antes que las del re-pick, así que el orden por id la tomaba antes que la segunda fila de la línea del Pack.
    [Fact]
    public async Task APackShortNeverReleasesWhatAnUnfinishedCrossDockLeftInTheStation()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var other = await f.Receiving.VariantAsync("V-OTRA");
        await f.Outbound.StockAsync(f.Outbound.Bin, 10m);
        await f.Outbound.StockAsync(f.Outbound.Bin, 1m, other);
        // La otra variante deja el Pack abierto cuando la línea de V se cierra corta.
        var source = await f.Outbound.ReservedOrderAsync([f.Outbound.Line(5m), f.Outbound.Line(5m), f.Outbound.Line(1m, other)]);
        var released = await f.Outbound.ReleaseAsync(source.Id);
        var allocated = await f.Outbound.AllocateAsync(released.Id, released.Version);
        // Sin permiso de almacenar: «siguiente» no le puede dar el CrossDock.
        var (_, picker) = await SeedMemberAsync(f.Outbound.Factory, OperatorSubject, WmsPermissions.DocumentRead, WmsPermissions.PickPerform);
        using var _p = picker;
        await PickEverythingAsync(await NextAsync(picker, f.Outbound.WarehouseId));
        var (_, packer) = await SeedPackerAsync(f.Outbound);
        using var _k = packer;
        var pack = await NextAsync(packer, f.Outbound.WarehouseId);
        Assert.Equal("Pack", pack.Type);

        // No aparece nada de V: las dos líneas quedan cortas y sin stock.
        pack = await OkAsync(await OutboundPickingApiTests.ShortRawAsync(packer, pack, LineOf(pack, f.Variant), 0, "PackShort"));
        Assert.Equal("Short", (await f.Outbound.GetAsync(allocated.Id)).Status);
        // Se cruzan 3 para la primera línea; el resto se repone del bin y se recoge antes de que el CrossDock empiece.
        await f.ReceiveAsync(3m);
        await f.Outbound.StockAsync(f.Outbound.Bin, 7m);
        var current = await f.Outbound.GetAsync(allocated.Id);
        await f.Outbound.AllocateAsync(current.Id, current.Version);
        await PickEverythingAsync(await NextAsync(picker, f.Outbound.WarehouseId));
        var (_, dockHand) = await SeedMemberAsync(f.Outbound.Factory, SecondOperatorSubject, WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform);
        using var _d = dockHand;
        var crossDock = await NextCrossDockAsync(f, dockHand);
        crossDock = await OkAsync(await ConfirmRawAsync(dockHand, crossDock, 1m, f.Outbound.Packing));
        pack = await GetAsync(packer, pack.Id);
        var repicked = pack.Lines.Single(line => line.VariantId == f.Variant && line.LineStatus == "Open");
        Assert.Equal(7m, repicked.QuantityPlanned);

        var response = await OutboundPickingApiTests.ShortRawAsync(packer, pack, pack.Lines.ToList().IndexOf(repicked), 0, "PackShort");

        await OkAsync(response);
        // Lo cruzado sigue apartado para su línea: el CrossDock termina sin tropezar con una fila cerrada.
        await OkAsync(await ConfirmRawAsync(dockHand, crossDock, 2m, f.Outbound.Packing));
        // El invariante de §5.5 con las dos variantes: AssertInvariantAsync sólo suma los saldos de V.
        var after = await f.Outbound.GetAsync(allocated.Id);
        var located = await ScalarAsync<decimal>(
            f.Outbound.Database,
            "SELECT coalesce(sum(quantity), 0) FROM wms.reservations WHERE demand_id = @d AND status = 'Open' AND location_id IS NOT NULL",
            ("d", allocated.OrderId));
        Assert.Equal(after.QuantityRequested - after.Lines.Sum(line => line.QuantityWaived), located + after.QuantityShort);
        Assert.Equal(located, await f.Outbound.TotalReservedAsync() + await f.Outbound.TotalReservedAsync(other));

        static int LineOf(TaskDto task, Guid variant) => task.Lines.ToList().FindIndex(line => line.VariantId == variant && line.LineStatus == "Open");

        async Task PickEverythingAsync(TaskDto pick)
        {
            Assert.Equal("Pick", pick.Type);
            for (var index = 0; index < pick.Lines.Count; index++)
            {
                pick = await OkAsync(await TakeRawAsync(picker, pick, index, pick.Lines[index].QuantityPlanned));
            }

            await OkAsync(await DeliverRawAsync(picker, pick, f.Outbound.Packing));
        }
    }
}
