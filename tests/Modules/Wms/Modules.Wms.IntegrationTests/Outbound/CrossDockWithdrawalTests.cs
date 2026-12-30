using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using Modules.Wms.IntegrationTests.Inbound;
using Npgsql;
using static Modules.Wms.IntegrationTests.Outbound.CrossDockClosingTests;
using static Modules.Wms.IntegrationTests.Outbound.CrossDockTaskTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T8 §5.6: cancelar el pedido, <c>accept-short</c> y <c>Adjust</c> con mercancía cruzada en el muelle.</summary>
public sealed class CrossDockWithdrawalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // El muelle es el de la bodega, no el que diga el rol (que se puede editar).
    [Theory]
    [InlineData(0, "Receiving")]
    [InlineData(2, "Storage")]
    public async Task CancellingTheOrderReturnsWhatWasAtTheDock(int moved, string dockRole)
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        if (moved > 0)
        {
            await OkAsync(await ConfirmRawAsync(client, task, moved, f.Outbound.Packing));
        }

        await ExecuteAsync(
            f.Outbound.Database, "UPDATE wms.locations SET role = @r WHERE id = @id", ("r", dockRole), ("id", f.Outbound.Setup.Receiving));
        var cancelled = await f.Outbound.CancelRawAsync(order.Id, (await f.Outbound.GetAsync(order.Id)).Version);

        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.Equal($"Available|{5 - moved}|Ready", await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal((decimal)moved, await ScalarAsync<decimal>(
            f.Outbound.Database,
            """
            SELECT coalesce(sum(l.quantity_planned), 0) FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Putaway' AND t.source_id = @s AND l.from_location_id = @p
            """,
            ("s", order.Id),
            ("p", f.Outbound.Packing)));
        Assert.Equal(0m, await f.Outbound.TotalReservedAsync());
        Assert.Equal(moved > 0 ? "Done" : "Cancelled", (await GetAsync(f.Outbound.Manager, task.Id)).Status);
    }

    // H-10: lo que viene en camino todavía puede llegar.
    [Fact]
    public async Task AcceptShortWithAnOpenCrossDockIs422()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        await f.Outbound.StockAsync(f.Outbound.Bin, 1m);
        var order = await f.ShortOrderAsync(5m);
        await f.ReceiveAsync(2m);
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.settings SET partial_dispatch_enabled = true");
        var current = await f.Outbound.GetAsync(order.Id);
        Assert.Equal("Short", current.Status);

        var response = await f.Outbound.Manager.PostAsJsonAsync(
            $"{f.Outbound.Url}/outbound-orders/{order.Id}/accept-short", new { version = current.Version, note = "Va lo que hay" }, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.outbound.invalid_transition", await CodeOfAsync(response));
        Assert.Equal((2m, 2m), (await f.Outbound.GetAsync(order.Id)) is var dto ? (dto.QuantityAwaiting, dto.QuantityShort) : default);
    }

    // La fila del muelle se suelta entera: no hay cómo achicar la línea de una tarea. Lo que sobraba de ella vuelve a ser demanda.
    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public async Task AdjustReleasesWhatWasAtTheDock(int received)
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, _, incidentId) = await ChangedOrderAsync(f, (a, b) => [a with { Quantity = 3m }, b]);
        await ReceiveBothAsync(f, received, 0m, null);

        await AdjustAsync(f, incidentId);

        Assert.Equal($"Available|{received}|Ready", await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal(0m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));
        Assert.Equal("Cancelled", await ScalarAsync<string>(f.Outbound.Database, "SELECT status FROM wms.tasks WHERE type = 'CrossDock'"));
        var line = (await f.Outbound.GetAsync(order.Id)).Lines.Single(candidate => candidate.VariantId == f.Variant);
        Assert.Equal((3m, 0m, 0m, 3m), (line.QuantityRequested, line.QuantityAllocated, line.QuantityAwaiting, line.QuantityShort));
        await AssertInvariantAsync(f, order);
    }

    // Revisión T8a #5: la línea del pedido desaparece con su mercancía en el muelle y la otra ya confirmada. Cortar la última línea abierta cierra
    // la tarea, y su cierre cuenta lo que sí llegó a empaque sin tocar la línea cancelada.
    [Fact]
    public async Task AdjustThatDropsALineMidCrossDockClosesItWithWhatArrived()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, other, incidentId) = await ChangedOrderAsync(f, (a, _) => [a]);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing, line: 0));

        await AdjustAsync(f, incidentId);

        Assert.Equal("Done", (await GetAsync(f.Outbound.Manager, task.Id)).Status);
        var dto = await f.Outbound.GetAsync(order.Id);
        Assert.Equal("Picked", dto.Status);
        Assert.Equal(("Cancelled", 0m), dto.Lines.Single(line => line.VariantId == other) is var dropped ? (dropped.LineStatus, dropped.QuantityAwaiting) : default);
        Assert.Equal((5m, 5m), dto.Lines.Single(line => line.VariantId == f.Variant) is var kept ? (kept.QuantityAllocated, kept.QuantityPicked) : default);
        Assert.Equal("Available|1|Ready", await ReturnsFromDockAsync(f, order.Id));
        Assert.Contains(await PacksAsync(f.Outbound, order.Id), pack => pack.Status == "Ready");
    }

    // Revisión T8a #5: lo que el CrossDock ya dejó en la estación no cuenta como entregado hasta que cierra. Quitarlo antes era un 500.
    [Fact]
    public async Task AdjustOfWhatAnOpenCrossDockAlreadyMovedIs422UntilItCloses()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, other, incidentId) = await ChangedOrderAsync(f, (_, b) => [b]);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing, line: 0));

        var early = await AdjustRawAsync(f, incidentId);

        Assert.Equal("wms.incident.resolution_not_allowed", await CodeOfAsync(early));
        await OkAsync(await ConfirmRawAsync(client, task, 1m, f.Outbound.Packing, line: 1));
        await AdjustAsync(f, incidentId);
        var dto = await f.Outbound.GetAsync(order.Id);
        Assert.Equal("Cancelled", dto.Lines.Single(line => line.VariantId == f.Variant).LineStatus);
        Assert.Equal(0m, await f.Outbound.TotalReservedAsync());
        Assert.Equal(1m, await f.Outbound.TotalReservedAsync(other));
    }

    // Riesgo T8 #4: la línea que el operario declaró corta no encontró su mercancía (la verifica el Count del muelle). Cancelar el pedido con otra
    // línea del mismo CrossDock abierta suelta su asignación, pero no devuelve con un Putaway lo que no está.
    [Fact]
    public async Task CancellingTheOrderNeverReturnsWhatACrossDockShortDidNotFind()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var other = await CreateVariantAsync(f.Outbound.Factory, "V-OTRA", null, [12]);
        var source = await f.Outbound.ReservedOrderAsync([f.Outbound.Line(5m), f.Outbound.Line(1m, other)]);
        var released = await f.Outbound.ReleaseAsync(source.Id);
        var order = await f.Outbound.AllocateAsync(released.Id, released.Version);
        Assert.Equal("Short", order.Status);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await CrossDockTaskTests.ShortRawAsync(client, task, 0m, line: 0));

        var cancelled = await f.Outbound.CancelRawAsync(order.Id, (await f.Outbound.GetAsync(order.Id)).Version);

        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.Equal("Available|1|Ready", await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal((0m, 0m), (await f.Outbound.TotalReservedAsync(), await f.Outbound.TotalReservedAsync(other)));
    }

    // Riesgo T8 #4: Adjust baja la línea cuyo CrossDock la declaró corta, con otra línea de la tarea abierta. La fila del muelle se suelta, pero lo
    // que no estaba no vuelve con un Putaway.
    [Fact]
    public async Task AdjustNeverReturnsWhatACrossDockShortDidNotFind()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, other, incidentId) = await ChangedOrderAsync(f, (_, b) => [b]);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await CrossDockTaskTests.ShortRawAsync(client, task, 0m, line: 0));

        await AdjustAsync(f, incidentId);

        Assert.Equal(string.Empty, await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal((0m, 1m), (await f.Outbound.TotalReservedAsync(), await f.Outbound.TotalReservedAsync(other)));
        Assert.Equal("InProgress", (await GetAsync(f.Outbound.Manager, task.Id)).Status);
        var line = (await f.Outbound.GetAsync(order.Id)).Lines.Single(candidate => candidate.VariantId == f.Variant);
        Assert.Equal(("Cancelled", 0m), (line.LineStatus, line.QuantityAwaiting));
    }

    // Riesgo T8 #6: Adjust cancela la última línea abierta del CrossDock y su cierre suelta la fila de la línea corta. Lo soltado por los dos viaja
    // en la única llamada al ledger de Adjust; antes el cierre hacía una segunda.
    [Fact]
    public async Task AdjustThatClosesTheCrossDockPostsToTheLedgerOnce()
    {
        var spy = new LedgerSpy();
        await using var f = await CrossDockFixture.CreateAsync(ledger: spy);
        var (order, other, incidentId) = await ChangedOrderAsync(f, (a, _) => [a]);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await CrossDockTaskTests.ShortRawAsync(client, task, 0m, line: 0));
        spy.Batches.Clear();

        await AdjustAsync(f, incidentId);

        Assert.Single(spy.Batches);
        Assert.True((await GetAsync(f.Outbound.Manager, task.Id)).Status is "Done" or "Cancelled");
        Assert.Equal("Available|1|Ready", await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal((0m, 0m), (await f.Outbound.TotalReservedAsync(), await f.Outbound.TotalReservedAsync(other)));
        var line = (await f.Outbound.GetAsync(order.Id)).Lines.Single(candidate => candidate.VariantId == f.Variant);
        Assert.Equal((5m, 0m, 5m), (line.QuantityRequested, line.QuantityAwaiting, line.QuantityShort));
    }

    // Riesgo T8 #6 (revisión): lo que el cierre del CrossDock soltaba lo reasignaba su gancho, que auditaba wms.outbound.allocated. Ahora lo
    // reasigna el alocador de Adjust, en la misma llamada al ledger, y la auditoría tiene que quedar igual.
    [Fact]
    public async Task AdjustThatClosesTheCrossDockAuditsTheReallocation()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, other, incidentId) = await ChangedOrderAsync(f, (a, _) => [a]);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await CrossDockTaskTests.ShortRawAsync(client, task, 0m, line: 0));
        await f.Outbound.StockAsync(f.Outbound.Bin, 5m);
        var audited = await CountAuditEntriesAsync(f.Outbound.Factory, "wms.outbound.allocated", order.Id.ToString());

        await AdjustAsync(f, incidentId);

        Assert.Equal(5m, (await f.Outbound.GetAsync(order.Id)).Lines.Single(line => line.VariantId == f.Variant).QuantityAllocated);
        Assert.Equal(audited + 1, await CountAuditEntriesAsync(f.Outbound.Factory, "wms.outbound.allocated", order.Id.ToString()));
        // El texto lleva la escala del decimal que sale de la base ("5.000000"), como el que escribe el cierre: se compara el número.
        var quantityAllocated = await ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT changed_fields ->> 'quantityAllocated' FROM audit.entries
            WHERE action = 'wms.outbound.allocated' AND resource_id = @id ORDER BY occurred_at DESC LIMIT 1
            """,
            ("id", order.Id.ToString()));
        Assert.Equal(5m, decimal.Parse(quantityAllocated!, System.Globalization.CultureInfo.InvariantCulture));
    }

    // Riesgo T8 R-b (owner, 2026-12-04): la cancelación del pedido cierra el CrossDock y suelta la fila de la línea corta. Si el Count del muelle de
    // esa línea termina sin diferencia al mismo tiempo, el conteo ve la tarea abierta (no devuelve) y la cancelación ve la novedad abierta (tampoco).
    // La cancelación toma el candado del Count pendiente, como el cierre: espera a que termine y entonces lo devuelve ella.
    [Fact]
    public async Task CancellingTheOrderWaitsForThePendingDockCountOfACrossDockShort()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await TwoLineCrossDockAsync(f);
        using var _c = client;
        Assert.Equal("InProgress", (await OkAsync(await CrossDockTaskTests.ShortRawAsync(client, task, 0m))).Status);
        var version = (await f.Outbound.GetAsync(order.Id)).Version;
        var (holder, hold) = await HoldTheDockCountAsync(f);
        await using var _h = holder;
        await using var _t = hold;

        var cancelling = Task.Run(() => f.Outbound.CancelRawAsync(order.Id, version), Ct);
        await WaitForARowLockWaiterAsync(f, holder, cancelling, "The cancellation did not wait for the pending dock Count.");
        await FinishTheCountWithoutDifferenceAsync(holder, hold);
        var cancelled = await cancelling;

        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.Equal("Available|5|Ready", await ReturnsFromDockAsync(f, order.Id));
        Assert.Equal(0m, await f.Outbound.TotalReservedAsync());
    }

    // Riesgo T8 R-b: lo mismo con Adjust que cancela la última línea abierta del CrossDock y lo deja cerrado.
    [Fact]
    public async Task AdjustThatClosesTheCrossDockWaitsForThePendingDockCountOfItsShort()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, other, incidentId) = await ChangedOrderAsync(f, (a, _) => [a]);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await CrossDockTaskTests.ShortRawAsync(client, task, 0m, line: 0));
        var (holder, hold) = await HoldTheDockCountAsync(f);
        await using var _h = holder;
        await using var _t = hold;

        var adjusting = Task.Run(() => AdjustRawAsync(f, incidentId), Ct);
        await WaitForARowLockWaiterAsync(f, holder, adjusting, "Adjust did not wait for the pending dock Count.");
        await FinishTheCountWithoutDifferenceAsync(holder, hold);
        var adjusted = await adjusting;

        Assert.True(adjusted.IsSuccessStatusCode, await BodyAsync(adjusted));
        Assert.True((await GetAsync(f.Outbound.Manager, task.Id)).Status is "Done" or "Cancelled");
        Assert.Equal("1,5", await ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT string_agg(trim_scale(l.quantity_planned)::text, ',' ORDER BY l.quantity_planned)
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Putaway' AND t.source_id = @s AND l.from_location_id = @d AND l.handling_unit_id IS NULL
            """,
            ("s", order.Id),
            ("d", f.Outbound.Setup.Receiving)));
    }

    // Tarjeta 945 (revisión): Adjust cierra el CrossDock soltando la fila de una línea declarada corta que además sube. Lo que sube abre demanda
    // y lo que vuelve del muelle se suma a la misma: una sola abierta por línea.
    [Fact]
    public async Task AdjustThatRaisesALineReleasedFromTheDockOpensOneDemand()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, other, incidentId) = await ChangedOrderAsync(f, (_, b) => [b with { Quantity = 2m }]);
        await ReceiveBothAsync(f, 5m, 1m, other);
        var (task, client) = await ClaimBothAsync(f);
        using var _c = client;
        await OkAsync(await CrossDockTaskTests.ShortRawAsync(client, task, 0m, line: 1));

        await AdjustAsync(f, incidentId);

        Assert.Equal("2", await ScalarAsync<string>(
            f.Outbound.Database,
            """
            SELECT coalesce(string_agg(trim_scale(quantity)::text, ','), '')
            FROM wms.reservations WHERE demand_id = @d AND variant_id = @v AND status = 'Open' AND location_id IS NULL
            """,
            ("d", order.OrderId),
            ("v", other)));
        await AssertInvariantAsync(f, order);
    }

    // Revisión de R-b: la cancelación bloqueaba los Count pendientes tarea por tarea, así que con dos CrossDock tomaba el Count de la primera tarea
    // (id mayor) y esperaba el de la segunda (id menor): un deadlock con el cierre de otro CrossDock que tuviera esos dos Count en orden. Ahora bloquea
    // todas las tareas y después todos los Count en orden ascendente: mientras espera el menor no tiene el mayor.
    [Fact]
    public async Task CancellingAnOrderWithTwoCrossDocksLocksTheirPendingCountsInAscendingOrder()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var o = f.Outbound;
        var other = await CreateVariantAsync(o.Factory, "V-OTRA", null, [12]);
        var source = await o.ReservedOrderAsync([o.Line(2m), o.Line(3m), o.Line(2m, other), o.Line(3m, other)]);
        var released = await o.ReleaseAsync(source.Id);
        var order = await o.AllocateAsync(released.Id, released.Version);
        Assert.Equal("Short", order.Status);
        await f.ReceiveAsync(5m);
        var (_, otherReceipt) = await f.CountedReceiptAsync(5m, variant: other);
        await f.Receiving.ConfirmAsync(otherReceipt.Id, otherReceipt.Version);
        var (_, first) = await SeedOperatorAsync(o.Factory);
        using var _1 = first;
        var (_, second) = await SeedMemberAsync(o.Factory, SecondOperatorSubject, WmsPermissions.DocumentRead, WmsPermissions.PutawayPerform);
        using var _2 = second;
        var claimed = new[] { (Client: first, Task: await NextCrossDockAsync(f, first)), (Client: second, Task: await NextCrossDockAsync(f, second)) }
            .OrderBy(pair => pair.Task.Id)
            .ToArray();
        Assert.All(claimed, pair => Assert.Equal(2, pair.Task.Lines.Count));
        // La tarea que la cancelación recorre segunda (id mayor) se declara corta primero: su Count queda con el id menor.
        Assert.Equal("InProgress", (await OkAsync(await CrossDockTaskTests.ShortRawAsync(claimed[1].Client, claimed[1].Task, 0m))).Status);
        Assert.Equal("InProgress", (await OkAsync(await CrossDockTaskTests.ShortRawAsync(claimed[0].Client, claimed[0].Task, 0m))).Status);
        var countOf = async (Guid taskId) => await ScalarAsync<Guid>(
            o.Database, "SELECT verification_task_id FROM wms.incidents WHERE type = 'ShortMove' AND source_task_id = @t", ("t", taskId));
        var (low, high) = (await countOf(claimed[1].Task.Id), await countOf(claimed[0].Task.Id));
        Assert.True(low.CompareTo(high) < 0);
        var version = (await o.GetAsync(order.Id)).Version;
        var (holder, hold) = await HoldTheDockCountAsync(f, low);
        await using var _h = holder;
        await using var _t = hold;

        var cancelling = Task.Run(() => o.CancelRawAsync(order.Id, version), Ct);
        await WaitForARowLockWaiterAsync(f, holder, cancelling, "The cancellation did not wait for the lower pending Count.");
        var highHeld = await IsRowLockedAsync(f, high);
        await hold.RollbackAsync(Ct);
        var cancelled = await cancelling;

        Assert.False(highHeld, "The cancellation held the higher Count while waiting for the lower one.");
        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.Equal(0m, await o.TotalReservedAsync());
    }

    // Si otra transacción tiene la fila de esa tarea: FOR UPDATE NOWAIT falla con 55P03.
    private static async Task<bool> IsRowLockedAsync(CrossDockFixture f, Guid taskId)
    {
        await using var probe = new NpgsqlConnection(f.Outbound.Database.GetConnectionString());
        await probe.OpenAsync(Ct);
        await using var transaction = await probe.BeginTransactionAsync(Ct);
        await using var take = new NpgsqlCommand("SELECT id FROM wms.tasks WHERE id = @id FOR UPDATE NOWAIT", probe, transaction);
        take.Parameters.AddWithValue("id", taskId);
        try
        {
            await take.ExecuteScalarAsync(Ct);
            return false;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return true;
        }
    }

    /// <summary>Sostiene desde afuera la fila del <c>Count</c> que verifica la línea corta, como el contador que la está cerrando.</summary>
    private static async Task<(NpgsqlConnection Holder, NpgsqlTransaction Hold)> HoldTheDockCountAsync(CrossDockFixture f, Guid? count = null)
    {
        var countId = count ?? await ScalarAsync<Guid>(
            f.Outbound.Database, "SELECT verification_task_id FROM wms.incidents WHERE type = 'ShortMove' AND status = 'Open'");
        var holder = new NpgsqlConnection(f.Outbound.Database.GetConnectionString());
        await holder.OpenAsync(Ct);
        var hold = await holder.BeginTransactionAsync(Ct);
        await using var take = new NpgsqlCommand("SELECT id FROM wms.tasks WHERE id = @id FOR UPDATE", holder, hold);
        take.Parameters.AddWithValue("id", countId);
        Assert.Equal(countId, (Guid)(await take.ExecuteScalarAsync(Ct))!);
        return (holder, hold);
    }

    /// <summary>Lo que deja el conteo sin diferencia en la novedad que verificaba (<c>Incident.ResolveBySystem</c>), y suelta la fila.</summary>
    private static async Task FinishTheCountWithoutDifferenceAsync(NpgsqlConnection holder, NpgsqlTransaction hold)
    {
        await using (var resolve = new NpgsqlCommand(
            """
            UPDATE wms.incidents
            SET status = 'Resolved', resolution = 'Accept', resolved_by = '00000000-0000-0000-0000-000000000000', resolved_at = now(),
                resolution_note = 'Verificada: sin diferencia.', version = version + 1
            WHERE type = 'ShortMove' AND status = 'Open'
            """,
            holder,
            hold))
        {
            Assert.Equal(1, await resolve.ExecuteNonQueryAsync(Ct));
        }

        await hold.CommitAsync(Ct);
    }

    // Alguien de la base espera la fila que sostiene holder; si la operación termina antes, no la esperó.
    private static async Task WaitForARowLockWaiterAsync(CrossDockFixture f, NpgsqlConnection holder, Task operation, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && !operation.IsCompleted)
        {
            var waiting = await ScalarAsync<long>(
                f.Outbound.Database,
                """
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND @holder = ANY (pg_blocking_pids(pid))
                """,
                ("holder", holder.ProcessID));
            if (waiting >= 1)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail(failure);
    }

    /// <summary>Un pedido (5 de la variante y 1 de otra) empacado que Quotations cambió antes de terminar: su novedad <c>OrderChanged</c> queda abierta
    /// y el supervisor cancela el <c>Pack</c>, así que el pedido queda corto por todo.</summary>
    private static async Task<(OutboundOrderDto Order, Guid Other, Guid IncidentId)> ChangedOrderAsync(
        CrossDockFixture f, Func<WmsOrderLine, WmsOrderLine, IReadOnlyList<WmsOrderLine>> change)
    {
        var o = f.Outbound;
        var other = await CreateVariantAsync(o.Factory, "V-OTRA", null, [12]);
        await o.StockAsync(o.Bin, 5m);
        await o.StockAsync(o.Bin, 1m, other);
        var source = await o.ReservedOrderAsync([o.Line(5m), o.Line(1m, other)]);
        var released = await o.ReleaseAsync(source.Id);
        await o.AllocateAsync(released.Id, released.Version);
        var (_, picker) = await SeedPickerAsync(o, "01900000-0000-7000-8000-000000000017");
        using var _p = picker;
        var pick = await NextAsync(picker, o.WarehouseId);
        for (var line = 0; line < 2; line++)
        {
            await OkAsync(await TakeRawAsync(picker, pick, line, pick.Lines[line].QuantityPlanned));
        }

        await OkAsync(await DeliverRawAsync(picker, pick, o.Packing));
        var (_, packer) = await SeedPackerAsync(o);
        using var _k = packer;
        var (pack, box) = await OpenBoxAsync(packer, await NextAsync(packer, o.WarehouseId), o.Packing);
        for (var line = 0; line < 2; line++)
        {
            pack = await OkAsync(await PackRawAsync(packer, pack, line, box, pack.Lines[line].QuantityPlanned));
        }

        pack = await OkAsync(await CloseBoxRawAsync(packer, pack, box));
        o.Orders.Update(source.Id, current => current with
        {
            Version = current.Version + 1,
            Lines = change(current.Lines.Single(line => line.VariantId == o.Variant), current.Lines.Single(line => line.VariantId == other)),
        });
        var incidentId = (await ProblemOfAsync(await FinishRawAsync(packer, pack))).GetProperty("incidentId").GetGuid();
        await ActionAsync(o.Manager, pack.Id, "cancel", new { reason = "Se rehace", version = (await GetAsync(o.Manager, pack.Id)).Version });
        var current = await o.GetAsync(released.Id);
        Assert.Equal(("Short", 6m), (current.Status, current.QuantityShort));
        return (current, other, incidentId);
    }

    private static async Task ReceiveBothAsync(CrossDockFixture f, decimal quantity, decimal otherQuantity, Guid? other)
    {
        var lines = new List<(Guid, Guid?, decimal)> { ReceivingFixture.Line(f.Variant, quantity) };
        if (other is not null)
        {
            lines.Add(ReceivingFixture.Line(other, otherQuantity));
        }

        var document = await f.Receiving.OpenDocumentAsync(f.Receiving.ConfirmedOrder([.. lines]).Id);
        var receipt = await f.Receiving.StartReceiptAsync(document.Id);
        await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(f.Variant, quantity));
        if (other is { } variant)
        {
            await f.Receiving.CountAsync(receipt.Id, ReceivingFixture.CountBody(variant, otherQuantity));
        }

        await f.Receiving.ConfirmAsync(receipt.Id, receipt.Version);
    }

    private static async Task<(TaskDto Task, HttpClient Client)> ClaimBothAsync(CrossDockFixture f)
    {
        var (_, client) = await SeedOperatorAsync(f.Outbound.Factory);
        var task = await NextCrossDockAsync(f, client);
        Assert.Equal([5m, 1m], task.Lines.Select(line => line.QuantityPlanned));
        return (task, client);
    }

    private static async Task<HttpResponseMessage> AdjustRawAsync(CrossDockFixture f, Guid incidentId)
    {
        var incident = (await f.Outbound.Manager.GetFromJsonAsync<IncidentDto>($"{f.Outbound.Url}/incidents/{incidentId}", Ct))!;
        return await f.Outbound.Manager.PostAsJsonAsync(
            $"{f.Outbound.Url}/incidents/{incidentId}/resolve", new { version = incident.Version, resolution = "Adjust" }, Ct);
    }

    private static async Task AdjustAsync(CrossDockFixture f, Guid incidentId)
    {
        var response = await AdjustRawAsync(f, incidentId);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
    }
}
