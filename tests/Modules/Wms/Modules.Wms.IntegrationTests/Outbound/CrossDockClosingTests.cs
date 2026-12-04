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

    /// <summary>Riesgo T8 #3: un pedido corto por 2 y una recepción de 5 dejan en el muelle 2 cruzados (<c>Available</c>) y 3 de sobrante
    /// (<c>Received</c>), en el mismo bin, variante y lote. El operario declara corto el <c>CrossDock</c> sin encontrar nada y otro cuenta el muelle a
    /// ciegas: <paramref name="counted"/> es todo lo físico del bin.</summary>
    private static async Task CountTheDockAfterACrossDockShortAsync(CrossDockFixture f, decimal counted)
    {
        await f.ShortOrderAsync(2m);
        await f.ReceiveAsync(5m);
        var (_, client) = await SeedOperatorAsync(f.Outbound.Factory);
        using var _c = client;
        await OkAsync(await ShortRawAsync(client, await NextCrossDockAsync(f, client), 0m));
        var (_, counter) = await SeedCounterAsync(f.Outbound.Factory);
        using var _k = counter;
        var count = await ReadAsync<TaskDto>(await NextRawAsync(counter, f.Outbound.WarehouseId));
        Assert.Equal("Count", count.Type);
        await OkAsync(await CountRawAsync(
            counter, count.Id, count.Lines[0].Id, CountBody(count.LeaseToken!.Value, f.Outbound.Setup.Receiving, counted), Guid.NewGuid().ToString()));
    }

    /// <summary>Las líneas del ajuste <c>CountVariance</c>: <c>estado|delta</c> por posición.</summary>
    private static Task<string> CountVarianceLinesAsync(CrossDockFixture f) =>
        ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT coalesce(string_agg(l.status || '|' || trim_scale(l.quantity_delta)::text, ',' ORDER BY l.position), '')
            FROM wms.adjustment_lines l JOIN wms.adjustments a ON a.id = l.adjustment_id WHERE a.reason = 'CountVariance'
            """);

    // Riesgo T8 #3 (opción A del owner, 2026-12-04): el conteo ciego del muelle ve juntos lo cruzado (Available) y el sobrante (Received), así que lo
    // esperado es la suma de los dos y la diferencia se reparte: un faltante sale primero de lo Available (lo que el faltante esperaba encontrar) y
    // luego de lo Received; un sobrante va a Received.
    [Theory]
    [InlineData(3, "Available|-2", "5", "3")]
    [InlineData(1, "Available|-2,Received|-2", "5", "1")]
    [InlineData(6, "Received|1", "5", "6")]
    public async Task TheDockCountOfACrossDockShortCountsTheWholeBinAndSplitsTheDifference(
        int counted, string lines, string expected, string actual)
    {
        await using var f = await CrossDockFixture.CreateAsync();

        await CountTheDockAfterACrossDockShortAsync(f, counted);

        Assert.Equal(lines, await CountVarianceLinesAsync(f));
        Assert.Equal($"{expected}|{actual}", await ScalarAsync<string>(
            f.Outbound.Database,
            "SELECT trim_scale(expected_qty)::text || '|' || trim_scale(actual_qty)::text FROM wms.incidents WHERE type = 'CountVariance'"));
    }

    // El ajuste de dos líneas se contabiliza: la frescura mira lo mismo que el conteo (Available + Received), no sólo la primera línea.
    [Fact]
    public async Task TheSplitCountVarianceOfTheDockPostsAgainstBothKeys()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await CountTheDockAfterACrossDockShortAsync(f, 1m);
        var adjustmentId = await ScalarAsync<Guid>(f.Outbound.Database, "SELECT id FROM wms.adjustments WHERE reason = 'CountVariance'");
        var (_, approver) = await SeedMemberAsync(
            f.Outbound.Factory, "01900000-0000-7000-8000-000000000026", WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);
        using var _a = approver;

        var approved = await AdjustmentTestSupport.ActionRawAsync(approver, adjustmentId, "approve", new { version = 1L });
        Assert.True(approved.IsSuccessStatusCode, await BodyAsync(approved));
        var posted = await AdjustmentTestSupport.PostRawAsync(approver, adjustmentId, (await ReadAsync<AdjustmentDto>(approved)).Version);
        Assert.True(posted.IsSuccessStatusCode, await BodyAsync(posted));

        Assert.Equal("Received|1", await DockBalancesAsync(f));
    }

    // Riesgo T8 R-a (owner, 2026-12-04): el conteo con diferencia no devuelve nada (lo decide el ajuste). Contar 4 donde había 2 cruzados y 3 de
    // sobrante descuenta 1 de lo Available; al contabilizar, el otro cruzado sigue Available y sin reserva en el muelle, y vuelve con el mismo
    // Putaway de devolución del conteo sin diferencia: lo que faltaba (2), sin pasar de lo que queda libre (1).
    [Fact]
    public async Task PostingTheDockCountVarianceReturnsTheCrossDockedStockThatSurvivesIt()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await CountTheDockAfterACrossDockShortAsync(f, 4m);
        Assert.Equal("Available|-1", await CountVarianceLinesAsync(f));
        var outboundId = await ScalarAsync<Guid>(f.Outbound.Database, "SELECT id FROM wms.outbound_orders");
        Assert.Equal(string.Empty, await ReturnsFromDockAsync(f, outboundId));
        var adjustmentId = await ScalarAsync<Guid>(f.Outbound.Database, "SELECT id FROM wms.adjustments WHERE reason = 'CountVariance'");
        var (_, approver) = await SeedMemberAsync(
            f.Outbound.Factory, "01900000-0000-7000-8000-000000000026", WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);
        using var _a = approver;

        var approved = await AdjustmentTestSupport.ActionRawAsync(approver, adjustmentId, "approve", new { version = 1L });
        Assert.True(approved.IsSuccessStatusCode, await BodyAsync(approved));
        var posted = await AdjustmentTestSupport.PostRawAsync(approver, adjustmentId, (await ReadAsync<AdjustmentDto>(approved)).Version);
        Assert.True(posted.IsSuccessStatusCode, await BodyAsync(posted));

        Assert.Equal("Available|1,Received|3", await DockBalancesAsync(f));
        Assert.Equal("Available|1|Ready", await ReturnsFromDockAsync(f, outboundId));
    }

    // La sospecha del riesgo 3: si el conteo no encuentra diferencia, lo cruzado sí estaba. El cierre del CrossDock ya soltó su asignación y no lo
    // devolvió (la línea se declaró corta), así que sin un Putaway quedaría Available en el muelle, donde nadie lo asigna (D-3).
    [Fact]
    public async Task ADockCountWithoutDifferenceReturnsTheCrossDockedStockWithAPutaway()
    {
        await using var f = await CrossDockFixture.CreateAsync();

        await CountTheDockAfterACrossDockShortAsync(f, 5m);

        Assert.Equal(string.Empty, await CountVarianceLinesAsync(f));
        Assert.Equal("Resolved", await ScalarAsync<string>(f.Outbound.Database, "SELECT status FROM wms.incidents WHERE type = 'ShortMove'"));
        Assert.Equal("Available|2,Received|3", await DockBalancesAsync(f));
        Assert.Equal("Available|2|Ready,Received|3|Ready", await ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT string_agg(l.stock_status || '|' || trim_scale(l.quantity_planned)::text || '|' || t.status, ',' ORDER BY l.stock_status)
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type = 'Putaway' AND l.from_location_id = @d
            """,
            ("d", f.Outbound.Setup.Receiving)));
    }

    /// <summary>Un pedido corto con dos líneas de la misma variante (2 y 3) y una recepción de 5: un solo <c>CrossDock</c> de dos líneas, todo
    /// <c>Available</c> en el muelle, reclamado por un operario.</summary>
    internal static async Task<(OutboundOrderDto Order, TaskDto Task, HttpClient Operator)> TwoLineCrossDockAsync(CrossDockFixture f)
    {
        var source = await f.Outbound.ReservedOrderAsync([f.Outbound.Line(2m), f.Outbound.Line(3m)]);
        var released = await f.Outbound.ReleaseAsync(source.Id);
        var order = await f.Outbound.AllocateAsync(released.Id, released.Version);
        Assert.Equal("Short", order.Status);
        await f.ReceiveAsync(5m);
        var (_, client) = await SeedOperatorAsync(f.Outbound.Factory);
        var task = await NextCrossDockAsync(f, client);
        Assert.Equal(2, task.Lines.Count);
        return (order, task, client);
    }

    /// <summary>Cuenta el muelle con un contador que no reportó nada.</summary>
    private static async Task CountTheDockAsync(CrossDockFixture f, decimal counted)
    {
        var (_, counter) = await SeedCounterAsync(f.Outbound.Factory);
        using var _k = counter;
        var count = await ReadAsync<TaskDto>(await NextRawAsync(counter, f.Outbound.WarehouseId));
        Assert.Equal("Count", count.Type);
        await OkAsync(await CountRawAsync(
            counter, count.Id, count.Lines[0].Id, CountBody(count.LeaseToken!.Value, f.Outbound.Setup.Receiving, counted), Guid.NewGuid().ToString()));
    }

    // Revisión M1: con el CrossDock todavía abierto, lo que el conteo encontró sigue apartado por la línea corta (la tarea suelta sus filas al cerrar).
    // Devolverlo ya dejaría un Putaway trabado con 422 wms.stock.reserved; lo devuelve el cierre, una sola vez.
    [Fact]
    public async Task ADockCountWithoutDifferenceOnAnOpenCrossDockLeavesTheReturnToItsClosing()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await TwoLineCrossDockAsync(f);
        using var _c = client;
        var shorted = await OkAsync(await ShortRawAsync(client, task, 0m));
        Assert.Equal("InProgress", shorted.Status);

        await CountTheDockAsync(f, 5m);

        Assert.Equal("Resolved", await ScalarAsync<string>(f.Outbound.Database, "SELECT status FROM wms.incidents WHERE type = 'ShortMove'"));
        Assert.Equal(string.Empty, await ReturnsFromDockAsync(f, order.Id));

        await OkAsync(await ConfirmRawAsync(client, shorted, task.Lines[1].QuantityPlanned, f.Outbound.Packing, line: 1));

        Assert.Equal(
            $"Available|{task.Lines[0].QuantityPlanned.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}|Ready",
            await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal(0m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));
    }

    // Revisión M2: en el muelle Available y Received comparten el bin, así que comparten un solo Count abierto. Un faltante del CrossDock (Available)
    // y un QtyMismatch del Putaway del sobrante (Received) sobre el mismo bin enlazan el mismo conteo.
    [Fact]
    public async Task ACrossDockShortAndAPutawayQtyMismatchOnTheSameDockBinShareOneCount()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await f.ShortOrderAsync(2m);
        await f.ReceiveAsync(5m);
        var (_, client) = await SeedOperatorAsync(f.Outbound.Factory);
        using var _c = client;
        await OkAsync(await ShortRawAsync(client, await NextCrossDockAsync(f, client), 0m));
        var (_, stocker) = await SeedMemberAsync(
            f.Outbound.Factory, "01900000-0000-7000-8000-000000000016", WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform);
        using var _s = stocker;
        var putaway = await NextAsync(stocker, f.Outbound.WarehouseId);
        Assert.Equal("Putaway", putaway.Type);

        await OkAsync(await PostKeyedAsync(
            stocker,
            $"{TasksUrl()}/{putaway.Id}/lines/{putaway.Lines[0].Id}/short",
            new
            {
                leaseToken = putaway.LeaseToken,
                quantityFound = 0m,
                incidentType = "QtyMismatch",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            }));

        Assert.Equal(1L, await ScalarAsync<long>(
            f.Outbound.Database,
            "SELECT count(*) FROM wms.tasks WHERE type = 'Count' AND status NOT IN ('Done','Cancelled')"));
        Assert.Equal(1L, await ScalarAsync<long>(
            f.Outbound.Database,
            "SELECT count(DISTINCT verification_task_id) FROM wms.incidents WHERE type IN ('ShortMove','QtyMismatch')"));
    }

    private static Task<string> DockBalancesAsync(CrossDockFixture f) =>
        ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT coalesce(string_agg(status || '|' || trim_scale(on_hand)::text, ',' ORDER BY status), '') FROM wms.stock_balances
            WHERE location_id = @d AND variant_id = @v AND on_hand <> 0
            """,
            ("d", f.Outbound.Setup.Receiving),
            ("v", f.Variant));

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
