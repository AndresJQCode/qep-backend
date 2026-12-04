using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.IntegrationTests.Inbound;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T8 §5.2 y §5.3: la recepción aparta para los pedidos cortos lo que llegó.</summary>
public sealed class ReceivingCrossDockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // D-3: el muelle por defecto admite almacenamiento, así que un saldo Available ahí era candidato de reserva.
    // Revisión T8a #3: el rol del muelle se puede editar y la recepción sigue usando la ubicación, así que también se excluye por identidad.
    [Theory]
    [InlineData("Receiving")]
    [InlineData("Storage")]
    public async Task TheDockIsNeverAnAllocationCandidate(string role)
    {
        await using var f = await CrossDockFixture.CreateAsync(enabled: false);
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.locations SET role = @r WHERE id = @id", ("r", role), ("id", f.Outbound.Setup.Receiving));
        await f.Outbound.StockAsync(f.Outbound.Setup.Receiving, 5m);

        // ShortOrderAsync exige que la asignación deje el pedido Short aunque haya 5 en el muelle.
        var order = await f.ShortOrderAsync(5m);

        Assert.Equal((0m, 0m), (order.Lines[0].QuantityAllocated, order.Lines[0].QuantityAwaiting));
        Assert.Equal(0m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));
    }

    // O-4: apagado por defecto.
    [Fact]
    public async Task ConfirmingWithTheSwitchOffCreatesOnlyPutaway()
    {
        await using var f = await CrossDockFixture.CreateAsync(enabled: false);
        var order = await f.ShortOrderAsync(5m);

        await f.ReceiveAsync(8m);

        Assert.Equal((string.Empty, "8"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
        Assert.Equal((0m, 8m), (await f.Receiving.OnHandAtDockAsync(f.Variant, "Available"), await f.Receiving.OnHandAtDockAsync(f.Variant, "Received")));
        Assert.Equal("Short", (await f.Outbound.GetAsync(order.Id)).Status);
    }

    [Fact]
    public async Task ConfirmingCrossDocksTheShortQuantityAndPutsAwayTheRest()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var order = await f.ShortOrderAsync(5m, DateTimeOffset.UtcNow.AddDays(1));

        var (document, receipt) = await f.CountedReceiptAsync(8m);
        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Equal(("5", "3"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
        Assert.Equal((5m, 3m), (await f.Receiving.OnHandAtDockAsync(f.Variant, "Available"), await f.Receiving.OnHandAtDockAsync(f.Variant, "Received")));
        Assert.Equal(
            $"Ready|6|OutboundOrder|{order.Id}|{Guid.Empty}|Available|{f.Outbound.Setup.Receiving}|sin destino|con asignación|con vencimiento",
            await ScalarAsync<string>(
                f.Outbound.Database,
                """
                SELECT concat_ws('|', t.status, t.priority, t.source_type, t.source_id, t.created_by, l.stock_status, l.from_location_id,
                       CASE WHEN l.to_location_id IS NULL THEN 'sin destino' ELSE 'con destino' END,
                       CASE WHEN l.reservation_id IS NULL THEN 'sin asignación' ELSE 'con asignación' END,
                       CASE WHEN t.due_at IS NULL THEN 'sin vencimiento' ELSE 'con vencimiento' END)
                FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type = 'CrossDock'
                """));
        // Lo cruzado también se recibió: el documento suma la cantidad completa.
        Assert.Equal(8m, (await f.Receiving.GetDocumentAsync(document.Id)).Lines[0].ReceivedQty);
        Assert.Equal(1, await CountAuditEntriesAsync(f.Outbound.Factory, "wms.outbound.cross_dock_planned", order.Id.ToString()));
    }

    [Fact]
    public async Task TheCrossDockedQuantityIsReservedAtTheDockInTheSameBatch()
    {
        var ledger = new LedgerSpy();
        await using var f = await CrossDockFixture.CreateAsync(ledger: ledger);
        var order = await f.ShortOrderAsync(5m);
        ledger.Batches.Clear();

        await f.ReceiveAsync(8m);

        // Apartar no deja movimiento, así que la base no dice en qué lote fue: lo dice el único lote que recibió el ledger.
        var batch = Assert.Single(ledger.Batches);
        var dock = f.Outbound.Setup.Receiving;
        Assert.Equal(
            [(StockStatus.Available, 5m), (StockStatus.Received, 3m)],
            batch.Entries.Where(entry => entry.To.LocationId == dock).Select(entry => (entry.To.Status, entry.Quantity)).Order());
        var shift = Assert.Single(batch.ReservationShifts);
        Assert.Equal((dock, StockStatus.Available, 5m), (shift.Key.LocationId, shift.Key.Status, shift.Quantity));
        Assert.Equal(5m, await f.Outbound.ReservedAtAsync(dock));
        // La demanda de la línea se cerró: lo apartado no cuenta dos veces.
        Assert.Equal("Open:5", await f.Outbound.ReservationsAsync(order.OrderId, located: true));
        Assert.Equal("Released:5", await f.Outbound.ReservationsAsync(order.OrderId, located: false));
    }

    [Fact]
    public async Task ALineCoveredByCrossDockIsNoLongerShort()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var covered = await f.ShortOrderAsync(5m, DateTimeOffset.UtcNow.AddDays(1));
        var partly = await f.ShortOrderAsync(5m, DateTimeOffset.UtcNow.AddDays(2));

        await f.ReceiveAsync(7m);

        var first = await f.Outbound.GetAsync(covered.Id);
        Assert.Equal(("Pending", "Awaiting", 5m, 0m), (first.Status, first.Lines[0].LineStatus, first.Lines[0].QuantityAwaiting, first.Lines[0].QuantityShort));
        // Llegó menos de lo que faltaba: se cruza lo que llegó y sigue corto por el resto.
        var second = await f.Outbound.GetAsync(partly.Id);
        Assert.Equal(("Short", "Short", 2m, 3m), (second.Status, second.Lines[0].LineStatus, second.Lines[0].QuantityAwaiting, second.Lines[0].QuantityShort));
        Assert.Equal("Open:3", (await f.Outbound.ReservationsAsync(partly.OrderId, located: false)).Split(',').Single(row => row.StartsWith("Open", StringComparison.Ordinal)));
        Assert.Equal(string.Empty, await f.TaskQuantitiesAsync("Putaway"));
    }

    // Revisión T8a #1: un pedido corto por una fracción que la variante no admite no puede tumbar la recepción (el ledger la rechazaría siempre).
    [Fact]
    public async Task AShortFractionFinerThanTheVariantPrecisionIsNotCrossDocked()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var partly = await f.ShortOrderAsync(2.5m, DateTimeOffset.UtcNow.AddDays(1));
        // Con otro 0,5 la suma sería entera y el ledger dejaría pasar la entrada, pero no la confirmación de cada CrossDock.
        var none = await f.ShortOrderAsync(0.7m, DateTimeOffset.UtcNow.AddDays(2));
        var (_, receipt) = await f.CountedReceiptAsync(8m);
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.variant_profiles SET base_uom_precision = 0 WHERE variant_id = @v", ("v", f.Variant));

        var response = await f.Receiving.ConfirmRawAsync(receipt.Id, receipt.Version);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal((2m, 0m), (await f.CrossDockedForAsync(partly.Id), await f.CrossDockedForAsync(none.Id)));
        Assert.Equal("6", await f.TaskQuantitiesAsync("Putaway"));
        Assert.Equal(("Short", 0.5m), (await f.Outbound.GetAsync(partly.Id)) is var dto ? (dto.Status, dto.QuantityShort) : default);
    }

    // Revisión T8a #2: con un muelle que admite picking, la misma asignación no puede quedar en un Pick y en el CrossDock. Tampoco la de una línea
    // ya cancelada mientras la tarea sigue abierta: la suelta su cierre.
    [Fact]
    public async Task ADockThatAllowsPickingNeverPutsACrossDockAllocationInAPick()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.locations SET allows_picking = true WHERE id = @id", ("id", f.Outbound.Setup.Receiving));
        var other = await f.Receiving.VariantAsync("V-OTRA");
        var source = await f.Outbound.ReservedOrderAsync([f.Outbound.Line(5m), f.Outbound.Line(3m, other)]);
        var released = await f.Outbound.ReleaseAsync(source.Id);
        await f.Outbound.AllocateAsync(released.Id, released.Version);
        var document = await f.Receiving.OpenDocumentAsync(
            f.Receiving.ConfirmedOrder(ReceivingFixture.Line(f.Variant, 5m), ReceivingFixture.Line(other, 3m)).Id);
        var receipt = await f.Receiving.StartReceiptAsync(document.Id);
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(f.Variant, 5m));
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(other, 3m));

        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Equal("5,3", await f.TaskQuantitiesAsync("CrossDock"));
        Assert.Equal(string.Empty, await f.TaskQuantitiesAsync("Pick"));

        var taskId = await ScalarAsync<Guid>(f.Outbound.Database, "SELECT id FROM wms.tasks WHERE type = 'CrossDock'");
        var task = await GetAsync(f.Outbound.Manager, taskId);
        await ActionAsync(f.Outbound.Manager, taskId, $"lines/{task.Lines[0].Id}/cancel", new { reason = "No va", version = task.Version });
        await f.Outbound.AllocateAsync(released.Id, (await f.Outbound.GetAsync(released.Id)).Version);

        Assert.Equal(string.Empty, await f.TaskQuantitiesAsync("Pick"));
    }

    // D-10: si el cruce falla, falla la confirmación entera y no queda nada a medias. Reintentar con el problema resuelto confirma.
    [Fact]
    public async Task WhenTheCrossDockFailsTheWholeConfirmationFails()
    {
        var ledger = new LedgerSpy();
        await using var f = await CrossDockFixture.CreateAsync(ledger: ledger);
        var order = await f.ShortOrderAsync(5m);
        var (document, receipt) = await f.CountedReceiptAsync(8m);
        ledger.Fail = true;

        var response = await f.Receiving.ConfirmRawAsync(receipt.Id, receipt.Version);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.location.blocked", await CodeOfAsync(response));
        Assert.Equal(
            (string.Empty, string.Empty, 0m, 0m),
            (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway"),
             await f.Receiving.OnHandAtDockAsync(f.Variant, "Available"), await f.Receiving.OnHandAtDockAsync(f.Variant, "Received")));
        Assert.Equal((string.Empty, "Open:5"), (await f.Outbound.ReservationsAsync(order.OrderId, located: true), await f.Outbound.ReservationsAsync(order.OrderId, located: false)));
        var untouched = await f.Outbound.GetAsync(order.Id);
        Assert.Equal(("Short", order.Version, 5m), (untouched.Status, untouched.Version, untouched.QuantityShort));
        Assert.Equal(0m, (await f.Receiving.GetDocumentAsync(document.Id)).Lines[0].ReceivedQty);
        Assert.Equal(0, await CountAuditEntriesAsync(f.Outbound.Factory, "wms.outbound.cross_dock_planned", order.Id.ToString()));

        ledger.Fail = false;
        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);
        Assert.Equal(("5", "3"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
    }

    [Fact]
    public async Task RepeatingTheConfirmationCrossDocksOnce()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var order = await f.ShortOrderAsync(5m);
        var (_, receipt) = await f.CountedReceiptAsync(8m);

        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);
        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Equal(("5", "3"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
        Assert.Equal("Open:5", await f.Outbound.ReservationsAsync(order.OrderId, located: true));
        Assert.Equal(5m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));
    }

    // Novedad, lote que nace en la misma transacción y cruce: las tres numeraciones y el lote del ledger en una sola confirmación.
    [Fact]
    public async Task AReceiptWithAnIncidentAndANewLotAlsoCrossDocks()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var lotted = await f.Receiving.VariantAsync("V-LOTE");
        var document = await f.Receiving.OpenDocumentAsync(f.Receiving.ConfirmedOrder(ReceivingFixture.Line(lotted, 4m)).Id);
        await f.Receiving.SetTrackingAsync(lotted, "Lot");
        var order = await f.ShortOrderAsync(3m, variant: lotted);
        var receipt = await f.Receiving.StartReceiptAsync(document.Id);
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(lotted, 5m, lot: "L-1"));

        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Single(await f.Receiving.IncidentsOfAsync(document.Id, "OverReceipt"));
        Assert.Equal(("3", "1"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
        Assert.Equal(1L, await ScalarAsync<long>(
            f.Outbound.Database,
            """
            SELECT count(*) FROM wms.reservations r JOIN wms.lots l ON l.id = r.lot_id
            WHERE r.demand_id = @d AND r.location_id = @dock AND r.status = 'Open' AND r.quantity = 3 AND l.code = 'L-1'
            """,
            ("d", order.OrderId),
            ("dock", f.Outbound.Setup.Receiving)));
    }

    // Plan V-2: una asignación por línea del pedido y lote, aunque venga de dos líneas de compra.
    [Fact]
    public async Task TwoPurchaseLinesOfTheSameVariantMakeOneCrossDockLine()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var order = await f.ShortOrderAsync(5m);
        var (first, second) = (ReceivingFixture.Line(f.Variant, 3m), ReceivingFixture.Line(f.Variant, 4m));
        var document = await f.Receiving.OpenDocumentAsync(f.Receiving.ConfirmedOrder(first, second).Id);
        var receipt = await f.Receiving.StartReceiptAsync(document.Id);
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(f.Variant, 3m, first.LineId));
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(f.Variant, 4m, second.LineId));

        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);

        Assert.Equal(("5", "2"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
        Assert.Equal("Open:5", await f.Outbound.ReservationsAsync(order.OrderId, located: true));
        Assert.Equal([3m, 4m], (await f.Receiving.GetDocumentAsync(document.Id)).Lines.Select(line => line.ReceivedQty).Order());
        Assert.Equal((5m, 2m), (await f.Receiving.OnHandAtDockAsync(f.Variant, "Available"), await f.Receiving.OnHandAtDockAsync(f.Variant, "Received")));
    }

    // D-5 y D-7: una tarea por pedido, en orden de vencimiento con los sin fecha al final.
    [Fact]
    public async Task CrossDockPicksOrdersByDueAtNullsLast()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var undated = await f.ShortOrderAsync(4m);
        var late = await f.ShortOrderAsync(4m, DateTimeOffset.UtcNow.AddDays(5));
        var soon = await f.ShortOrderAsync(4m, DateTimeOffset.UtcNow.AddDays(1));

        await f.ReceiveAsync(9m);

        Assert.Equal(
            (4m, 4m, 1m),
            (await f.CrossDockedForAsync(soon.Id), await f.CrossDockedForAsync(late.Id), await f.CrossDockedForAsync(undated.Id)));
        Assert.Equal(3L, await ScalarAsync<long>(f.Outbound.Database, "SELECT count(*) FROM wms.tasks WHERE type = 'CrossDock'"));
    }

    [Fact]
    public async Task OnlyShortOrdersOfTheSameWarehouseAndOwnerAreCandidates()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        // Liberado y sin asignar: está Pending, no Short.
        var pending = await f.Outbound.ReleaseAsync((await f.Outbound.ReservedOrderAsync([f.Outbound.Line(5m)])).Id);
        var foreignOwner = await f.ShortOrderAsync(5m);
        var client = Guid.CreateVersion7();
        await ExecuteAsync(
            f.Outbound.Database,
            """
            INSERT INTO wms.owners (id, tenant_id, kind, name, is_active, version, created_at, updated_at)
            VALUES (@o, @t, 'Client', 'Otro dueño', true, 1, now(), now())
            """,
            ("o", client),
            ("t", OutboundFixture.Tenant));
        await ExecuteAsync(
            f.Outbound.Database, "UPDATE wms.outbound_orders SET owner_id = @o WHERE id = @id", ("o", client), ("id", foreignOwner.Id));
        var foreignWarehouse = await f.ShortOrderAsync(5m);
        var other = await CreateWarehouseAsync(f.Outbound.Manager, "MED");
        await ExecuteAsync(
            f.Outbound.Database, "UPDATE wms.outbound_orders SET warehouse_id = @w WHERE id = @id", ("w", other.Id), ("id", foreignWarehouse.Id));
        var otherVariant = await f.ShortOrderAsync(5m, variant: await f.Receiving.VariantAsync("V-OTRA"));

        // El único que sí se cruza, y el último en la fila: si otro fuera candidato, le quitaría lo recibido.
        var candidate = await f.ShortOrderAsync(5m);

        await f.ReceiveAsync(8m);

        Assert.Equal(("5", "3"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
        Assert.Equal(5m, await f.CrossDockedForAsync(candidate.Id));
        foreach (var id in new[] { pending.Id, foreignOwner.Id, foreignWarehouse.Id, otherVariant.Id })
        {
            Assert.Equal(0m, await f.CrossDockedForAsync(id));
        }
    }

    // §5.2 condición 2: sin estación activa no hay dónde dejar lo cruzado.
    [Fact]
    public async Task WithoutAnActivePackingStationNothingIsCrossDocked()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await f.ShortOrderAsync(5m);
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", f.Outbound.Packing));

        await f.ReceiveAsync(8m);

        Assert.Equal((string.Empty, "8"), (await f.TaskQuantitiesAsync("CrossDock"), await f.TaskQuantitiesAsync("Putaway")));
    }

    // D-8: los tres caminos del poster. El lote que nace en la misma transacción también se cruza.
    [Fact]
    public async Task CompleteLotAndLateCountAlsoCrossDock()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var lotted = await f.Receiving.VariantAsync("V-LOTE");
        var document = await f.Receiving.OpenDocumentAsync(
            f.Receiving.ConfirmedOrder(ReceivingFixture.Line(lotted, 10m), ReceivingFixture.Line(f.Variant, 10m)).Id);
        await f.Receiving.SetTrackingAsync(lotted, "Lot");
        var lotOrder = await f.ShortOrderAsync(3m, variant: lotted);
        var lateOrder = await f.ShortOrderAsync(6m);
        var receipt = await f.Receiving.StartReceiptAsync(document.Id);
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(lotted, 5m, lotUnknown: true));
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(f.Variant, 4m));
        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);
        Assert.Equal((0m, 4m), (await f.CrossDockedForAsync(lotOrder.Id), await f.CrossDockedForAsync(lateOrder.Id)));
        var late = await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(f.Variant, 3m));
        var missing = (await f.Receiving.IncidentsOfAsync(document.Id, "LotMissing"))[0].Id;
        var (other, _) = await f.Receiving.SecondMemberAsync();
        using var __ = other;

        await ResolveAsync(f, other, missing, "CompleteLot", "L-9");
        await ResolveAsync(f, other, late.LateCountIncidentId!.Value, "AcceptIntoStock", null);

        Assert.Equal((3m, 6m), (await f.CrossDockedForAsync(lotOrder.Id), await f.CrossDockedForAsync(lateOrder.Id)));
        // Sobraron 2 del lote y 1 del conteo tardío.
        Assert.Equal("2,1", await f.TaskQuantitiesAsync("Putaway"));
        Assert.Equal(1L, await ScalarAsync<long>(
            f.Outbound.Database,
            "SELECT count(*) FROM wms.reservations WHERE variant_id = @v AND location_id = @l AND lot_id IS NOT NULL AND status = 'Open'",
            ("v", lotted),
            ("l", f.Outbound.Setup.Receiving)));
    }

    // §7: el candado del pedido serializa a los dos. Gane quien gane, el pedido queda cubierto una sola vez.
    [Fact]
    public async Task ReceiptAndManualAllocateOfTheSameOrderSerialize()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var order = await f.ShortOrderAsync(5m);
        await f.Outbound.StockAsync(f.Outbound.Bin, 3m);
        var (_, receipt) = await f.CountedReceiptAsync(5m);

        var responses = await Task.WhenAll(
            f.Receiving.ConfirmRawAsync(receipt.Id, receipt.Version), f.Outbound.AllocateRawAsync(order.Id, order.Version));

        Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
        // Si la recepción ganó, la pantalla del supervisor quedó vieja (412).
        Assert.Contains(responses[1].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.PreconditionFailed });
        var line = (await f.Outbound.GetAsync(order.Id)).Lines[0];
        Assert.Equal((5m, 0m), (line.QuantityAllocated + line.QuantityAwaiting, line.QuantityShort));
        Assert.Equal(5m, await f.Outbound.TotalReservedAsync());
        Assert.Equal(0L, await ScalarAsync<long>(
            f.Outbound.Database,
            "SELECT count(*) FROM wms.reservations WHERE demand_id = @d AND location_id IS NULL AND status = 'Open'",
            ("d", order.OrderId)));
        // Lo que la recepción no cruzó fue a Putaway: nada se duplicó ni quedó sin tarea.
        Assert.Equal(5m, await ScalarAsync<decimal>(
            f.Outbound.Database,
            "SELECT sum(l.quantity_planned) FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type IN ('CrossDock', 'Putaway')"));
    }

    // Riesgo T8 #1: cada parte cruzada a medias gasta dos entradas del ledger (Available y Received). Una recepción que sin el cruce cabe en el
    // tope de LedgerBatch no puede dejar de confirmarse por encenderlo: lo que no cabe partido no se cruza y va a Putaway.
    [Fact]
    public async Task AReceiptThatFillsTheLedgerBatchStillConfirmsWithCrossDock()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var order = await f.ShortOrderAsync(5m);
        var other = await f.Receiving.VariantAsync("V-OTRA");
        var crossed = ReceivingFixture.Line(f.Variant, 8m);
        var rest = Enumerable.Range(0, LedgerBatch.MaxEntries - 1).Select(_ => ReceivingFixture.Line(other, 1m)).ToArray();
        var document = await f.Receiving.OpenDocumentAsync(f.Receiving.ConfirmedOrder([crossed, .. rest]).Id);
        var receipt = await f.Receiving.StartReceiptAsync(document.Id);
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(f.Variant, 8m, crossed.LineId));
        foreach (var line in rest)
        {
            await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(other, 1m, line.LineId));
        }

        var response = await f.Receiving.ConfirmRawAsync(receipt.Id, receipt.Version);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        Assert.Equal(string.Empty, await f.TaskQuantitiesAsync("CrossDock"));
        Assert.Equal((0m, 8m), (await f.Receiving.OnHandAtDockAsync(f.Variant, "Available"), await f.Receiving.OnHandAtDockAsync(f.Variant, "Received")));
        Assert.Equal(("Short", 5m), (await f.Outbound.GetAsync(order.Id)) is var dto ? (dto.Status, dto.QuantityShort) : default);
    }

    private static async Task ResolveAsync(CrossDockFixture f, HttpClient client, Guid incidentId, string resolution, string? lotCode)
    {
        var incident = (await f.Outbound.Manager.GetFromJsonAsync<IncidentDto>($"{f.Outbound.Url}/incidents/{incidentId}", Ct))!;
        var response = await client.PostAsJsonAsync(
            $"{f.Outbound.Url}/incidents/{incidentId}/resolve", new { version = incident.Version, resolution, lotCode }, Ct);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
    }
}
