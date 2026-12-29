using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>El reabastecimiento por demanda de un pedido de salida (spec T5 §5.5, D-6): lo que falta en picking se aparta en la reserva y
/// genera un <c>Replenish</c> de un paso, cuya asignación viaja con la mercancía. Contra el esquema migrado y el ledger real.</summary>
public sealed class OutboundReplenishApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un pedido de <paramref name="quantity"/> con <paramref name="picking"/> unidades en el bin de picking y <paramref name="reserve"/> en
    /// una ubicación de reserva (sin picking), ya liberado.</summary>
    private static async Task<(OutboundFixture F, Guid Reserve, WmsSourceOrder Order, OutboundOrderDto Released)> ArrangeAsync(
        decimal quantity, decimal picking, decimal reserve)
    {
        var f = await OutboundFixture.CreateAsync();
        return await DisposeOnFailureAsync(f.DisposeAsync, async () =>
        {
            var bin = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-01", allowsPicking: false);
            if (picking > 0m)
            {
                await f.StockAsync(f.Bin, picking);
            }

            if (reserve > 0m)
            {
                await f.StockAsync(bin.Id, reserve);
            }

            var order = await f.ReservedOrderAsync([f.Line(quantity)]);
            return (f, bin.Id, order, await f.ReleaseAsync(order.Id));
        });
    }

    private static Task<long> ReplenishCountAsync(OutboundFixture f, Guid outboundId, string? status = null) =>
        ScalarAsync<long>(
            f.Database,
            "SELECT count(*) FROM wms.tasks WHERE type = 'Replenish' AND source_id = @s AND (@st::text IS NULL OR status = @st)",
            ("s", outboundId),
            ("st", status));

    private static Task<Guid> ReplenishIdAsync(OutboundFixture f, Guid outboundId, string status) =>
        ScalarAsync<Guid>(
            f.Database,
            "SELECT id FROM wms.tasks WHERE type = 'Replenish' AND source_id = @s AND status = @st ORDER BY number LIMIT 1",
            ("s", outboundId),
            ("st", status));

    // Las filas de una misma pasada comparten fecha y un UUID v7 no ordena dentro del mismo milisegundo: se compara sin orden.
    private static async Task<string> SortedReservationsAsync(OutboundFixture f, Guid orderId) =>
        string.Join(',', (await f.ReservationsAsync(orderId, located: true)).Split(',', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));

    private static async Task<TaskDto> NextAsync(HttpClient client, Guid warehouseId)
    {
        var response = await NextRawAsync(client, warehouseId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync<TaskDto>(response);
    }

    private static async Task<HttpResponseMessage> ConfirmAsync(HttpClient client, TaskDto task, decimal quantity)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = task.Lines[0].FromLocationId,
                toLocationId = task.Lines[0].ToLocationId,
                quantity,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> ShortAsync(HttpClient client, TaskDto task, decimal found)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/short")
        {
            Content = JsonContent.Create(new
            {
                leaseToken = task.LeaseToken,
                quantityFound = found,
                incidentType = "ShortMove",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = "zebra-01",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task AnAllocationShortInPickingCreatesAReplenishAndKeepsTheReserveAssigned()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 8, picking: 3, reserve: 10);
        await using var _ = f;

        var dto = await f.AllocateAsync(released.Id, released.Version);

        // Pedido pendiente: 3 apartados en picking y 5 que llegan por reabastecimiento; nada sin cubrir.
        Assert.Equal(("Pending", 3m, 5m, 0m), (dto.Status, dto.QuantityAllocated, dto.QuantityAwaiting, dto.QuantityShort));
        var line = Assert.Single(dto.Lines);
        Assert.Equal("Awaiting", line.LineStatus);
        Assert.Equal(
            [(f.Bin, 3m, "Pickable"), (reserve, 5m, "Reserve")],
            line.Allocations.Select(allocation => (allocation.LocationId, allocation.Quantity, allocation.Kind)));
        // La reserva queda asignada en su bin: otro pedido no la toma.
        Assert.Equal(5m, await f.ReservedAtAsync(reserve));
        Assert.Equal(3m, await f.ReservedAtAsync(f.Bin));
        Assert.Equal("Open:3,Open:5", await SortedReservationsAsync(f, order.Id));
        // reservado = asignado + demanda restante = pedido: toda la demanda quedó cubierta.
        Assert.Equal("Released:8", await f.ReservationsAsync(order.Id, located: false));
        // Una tarea Replenish por línea, publicada y del sistema, del bin de reserva al de picking que ya guarda la variante.
        Assert.Equal(1L, await ReplenishCountAsync(f, released.Id, "Ready"));
        var task = await GetAsync(f.Manager, await ReplenishIdAsync(f, released.Id, "Ready"));
        Assert.Equal(("Replenish", 8, "OutboundOrder", released.Id), (task.Type, task.Priority, task.SourceType, task.SourceId));
        var taskLine = Assert.Single(task.Lines);
        Assert.Equal((reserve, f.Bin, 5m), (taskLine.FromLocationId, taskLine.ToLocationId, taskLine.QuantityPlanned));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.allocated", released.Id.ToString()));
    }

    // Revisión T8a #4: un muelle que admite picking no es destino de reposición, ni con el rol editado: lo que llegara ahí no sería candidato (D-3).
    [Theory]
    [InlineData("Receiving")]
    [InlineData("Storage")]
    public async Task AReplenishNeverGoesToTheReceivingDock(string role)
    {
        var (f, reserve, _, released) = await ArrangeAsync(quantity: 5, picking: 0, reserve: 10);
        await using var __ = f;
        await ExecuteAsync(
            f.Database,
            "UPDATE wms.locations SET allows_picking = true, putaway_priority = 99, role = @r WHERE id = @id",
            ("r", role),
            ("id", f.Setup.Receiving));

        await f.AllocateAsync(released.Id, released.Version);

        var task = await GetAsync(f.Manager, await ReplenishIdAsync(f, released.Id, "Ready"));
        Assert.Equal((reserve, f.Bin), (task.Lines[0].FromLocationId, task.Lines[0].ToLocationId));
    }

    [Fact]
    public async Task ConfirmingAReplenishMovesTheAllocationToPicking()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 8, picking: 3, reserve: 10);
        await using var _ = f;
        await f.AllocateAsync(released.Id, released.Version);
        var (_, client) = await SeedOperatorAsync(f.Factory);
        using var _c = client;
        var task = await NextAsync(client, f.WarehouseId);

        var response = await ConfirmAsync(client, task, 5);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((5m, 8m), (
            await OnHandAsync(f.Database, reserve, f.Variant, StockStatus.Available),
            await OnHandAsync(f.Database, f.Bin, f.Variant, StockStatus.Available)));
        // La asignación viajó con la mercancía: lo reservado pasó del bin de reserva al de picking.
        Assert.Equal((0m, 8m), (await f.ReservedAtAsync(reserve), await f.ReservedAtAsync(f.Bin)));
        Assert.Equal("Open:3,Open:5", await SortedReservationsAsync(f, order.Id));
        var dto = await f.GetAsync(released.Id);
        Assert.Equal(("Allocated", 8m, 0m, 0m), (dto.Status, dto.QuantityAllocated, dto.QuantityAwaiting, dto.QuantityShort));
        Assert.Equal("Allocated", Assert.Single(dto.Lines).LineStatus);
        Assert.All(dto.Lines[0].Allocations, allocation => Assert.Equal(("Pickable", f.Bin), (allocation.Kind, allocation.LocationId)));
        Assert.Equal(1L, await ReplenishCountAsync(f, released.Id, "Done"));
    }

    [Fact]
    public async Task APartialConfirmationLeavesTheRestAssignedInTheReserveAndTheLineFollowsIt()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 5, picking: 0, reserve: 10);
        await using var _ = f;
        await f.AllocateAsync(released.Id, released.Version);
        var (_, client) = await SeedOperatorAsync(f.Factory);
        using var _c = client;
        var task = await NextAsync(client, f.WarehouseId);

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(client, task, 2)).StatusCode);

        Assert.Equal((3m, 2m), (await f.ReservedAtAsync(reserve), await f.ReservedAtAsync(f.Bin)));
        var partial = await f.GetAsync(released.Id);
        var allocations = partial.Lines[0].Allocations.Select(allocation => (allocation.LocationId, allocation.Quantity, allocation.Kind)).ToList();
        Assert.Equal(2, allocations.Count);
        Assert.Contains((f.Bin, 2m, "Pickable"), allocations);
        Assert.Contains((reserve, 3m, "Reserve"), allocations);

        // La segunda confirmación lleva la fila que quedó en la reserva: sin seguir el resto, el ledger la rechazaría.
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(client, task, 3)).StatusCode);

        Assert.Equal((0m, 5m), (await f.ReservedAtAsync(reserve), await f.ReservedAtAsync(f.Bin)));
        var dto = await f.GetAsync(released.Id);
        Assert.Equal(("Allocated", 5m, 0m), (dto.Status, dto.QuantityAllocated, dto.QuantityAwaiting));
        Assert.Equal("Open:2,Open:3", await SortedReservationsAsync(f, order.Id));
    }

    [Fact]
    public async Task AShortReplenishReallocatesTheRest()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 5, picking: 0, reserve: 5);
        await using var _ = f;
        var other = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-02", allowsPicking: false);
        await f.StockAsync(other.Id, 5);
        await f.AllocateAsync(released.Id, released.Version);
        var (_, client) = await SeedOperatorAsync(f.Factory);
        using var _c = client;
        var task = await NextAsync(client, f.WarehouseId);

        var response = await ShortAsync(client, task, found: 2);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        // Llegaron 2 al picking con su asignación; los 3 que no llegaron se soltaron y la estrategia los pide a otra reserva (de la que acaba de
        // fallar no: el saldo todavía muestra lo que no está, y la diferencia la propone el conteo, DA-18): nace otro Replenish por lo que falta.
        var dto = await f.GetAsync(released.Id);
        Assert.Equal(("Pending", 2m, 3m, 0m), (dto.Status, dto.QuantityAllocated, dto.QuantityAwaiting, dto.QuantityShort));
        Assert.Equal((0m, 3m, 2m), (await f.ReservedAtAsync(reserve), await f.ReservedAtAsync(other.Id), await f.ReservedAtAsync(f.Bin)));
        Assert.Equal((1L, 1L), (await ReplenishCountAsync(f, released.Id, "Done"), await ReplenishCountAsync(f, released.Id, "Ready")));
        var next = await GetAsync(f.Manager, await ReplenishIdAsync(f, released.Id, "Ready"));
        Assert.Equal((other.Id, 3m), (next.Lines[0].FromLocationId, next.Lines[0].QuantityPlanned));
        // La demanda volvió con lo soltado y se cubrió otra vez con la nueva asignación.
        Assert.Equal("Released:5,Released:3", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal("Open:2,Open:3,Released:3", await SortedReservationsAsync(f, order.Id));
        Assert.Equal(5m, await f.TotalReservedAsync());
        // La re-asignación que dispara el cierre también se audita, con la misma acción que la asignación a mano: dos en total.
        Assert.Equal(2, await CountAuditEntriesAsync(f.Factory, "wms.outbound.allocated", released.Id.ToString()));
    }

    [Fact]
    public async Task AShortReplenishWithNothingElseToTakeLeavesTheLineShortAndTheDemandBack()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 5, picking: 0, reserve: 5);
        await using var _ = f;
        await f.AllocateAsync(released.Id, released.Version);
        var (_, client) = await SeedOperatorAsync(f.Factory);
        using var _c = client;
        var task = await NextAsync(client, f.WarehouseId);
        await ExecuteAsync(f.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @l", ("l", reserve));

        var response = await ShortAsync(client, task, found: 0);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await f.GetAsync(released.Id);
        Assert.Equal(("Short", 0m, 0m, 5m), (dto.Status, dto.QuantityAllocated, dto.QuantityAwaiting, dto.QuantityShort));
        Assert.Equal("Short", Assert.Single(dto.Lines).LineStatus);
        Assert.Equal(0m, await f.TotalReservedAsync());
        // Lo soltado vuelve a verse como demanda: el resumen de stock no se «desreserva».
        Assert.Equal("Released:5,Open:5", await f.ReservationsAsync(order.Id, located: false));
        Assert.Equal("Released:5", await f.ReservationsAsync(order.Id, located: true));
        Assert.Equal(1L, await ReplenishCountAsync(f, released.Id));
        // La re-asignación no apartó nada: igual que el handler, no deja auditoría de asignación (sólo la de la primera vez).
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.outbound.allocated", released.Id.ToString()));
    }

    [Fact]
    public async Task CancellingTheReplenishTaskReleasesItsReserveAndReplans()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 5, picking: 0, reserve: 5);
        await using var _ = f;
        await f.AllocateAsync(released.Id, released.Version);
        await ExecuteAsync(f.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @l", ("l", reserve));
        var id = await ReplenishIdAsync(f, released.Id, "Ready");
        var version = (await GetAsync(f.Manager, id)).Version;

        var cancelled = await ActionAsync(f.Manager, id, "cancel", new { reason = "no hay stock", version });

        Assert.Equal("Cancelled", cancelled.Status);
        var dto = await f.GetAsync(released.Id);
        Assert.Equal(("Short", 5m), (dto.Status, dto.QuantityShort));
        Assert.Equal(0m, await f.TotalReservedAsync());
        Assert.Equal("Released:5,Open:5", await f.ReservationsAsync(order.Id, located: false));
    }

    [Fact]
    public async Task CancellingTheOrderCancelsItsReplenish()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 8, picking: 3, reserve: 10);
        await using var _ = f;
        var allocated = await f.AllocateAsync(released.Id, released.Version);
        var taskId = await ReplenishIdAsync(f, released.Id, "Ready");

        var response = await f.CancelRawAsync(allocated.Id, allocated.Version);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Cancelled", (await f.GetAsync(released.Id)).Status);
        var task = await GetAsync(f.Manager, taskId);
        Assert.Equal(("Cancelled", "Cancelled"), (task.Status, Assert.Single(task.Lines).LineStatus));
        // La cancelación entra por el notificador, por el sistema: el evento no lleva persona y la reserva se soltó entera.
        Assert.Contains(task.Events, e => e.Kind == "Cancelled" && e.MemberId is null);
        Assert.Equal((0m, 0m), (await f.ReservedAtAsync(reserve), await f.ReservedAtAsync(f.Bin)));
        Assert.Equal(0m, await f.TotalReservedAsync());
        Assert.DoesNotContain("Open", await f.ReservationsAsync(order.Id, located: true));
        Assert.Equal(0L, await ReplenishCountAsync(f, released.Id, "Ready"));
    }

    [Fact]
    public async Task CancellingTheOrderLeavesTheDependentOfItsReplenishBlockedWithAnEvent()
    {
        var (f, reserve, _, released) = await ArrangeAsync(quantity: 5, picking: 0, reserve: 5);
        await using var _ = f;
        var allocated = await f.AllocateAsync(released.Id, released.Version);
        var replenishId = await ReplenishIdAsync(f, released.Id, "Ready");
        var dependent = WarehouseTask.CreateBlocked(
            WarehouseTaskType.Move,
            OutboundFixture.Tenant,
            $"T-{Guid.NewGuid():N}"[..32],
            new WarehouseId(f.WarehouseId),
            new OwnerId(f.Setup.OwnerId),
            [WarehouseTaskLine.Create(f.Variant, null, StockStatus.Available, new LocationId(f.Bin), new LocationId(reserve), 2)],
            TaskBlockedReason.WaitingReplenishment,
            TaskSourceType.Manual,
            null,
            DateTimeOffset.UtcNow);
        await using (var scope = f.Factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>();
            repository.Add(dependent);
            repository.AddDependency(TaskDependency.Create(OutboundFixture.Tenant, dependent.Id, replenishId));
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        var response = await f.CancelRawAsync(allocated.Id, allocated.Version);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Cancelled", (await GetAsync(f.Manager, replenishId)).Status);
        // La cancelación del pedido pasó por el notificador: el dependiente no se libera, y lo deja dicho.
        var blocked = await GetAsync(f.Manager, dependent.Id);
        Assert.Equal(("Blocked", "WaitingReplenishment"), (blocked.Status, blocked.BlockedReason));
        Assert.Contains(blocked.Events, e => e.Kind == "Blocked" && e.Detail == "dependencia cancelada");
    }

    [Fact]
    public async Task ACancelledEventAlsoCancelsTheReplenishAndAnOperatorHoldingItLosesTheLease()
    {
        var (f, reserve, order, released) = await ArrangeAsync(quantity: 5, picking: 0, reserve: 5);
        await using var _ = f;
        await f.AllocateAsync(released.Id, released.Version);
        var (_, client) = await SeedOperatorAsync(f.Factory);
        using var _c = client;
        var task = await NextAsync(client, f.WarehouseId);

        await f.ApplyEventAsync(
            "quotations.order.cancelled.v1", order.Id, 2, new Dictionary<string, object?> { ["source"] = "Shopify", ["fromPlatform"] = true });

        Assert.Equal("Cancelled", (await GetAsync(f.Manager, task.Id)).Status);
        Assert.Equal(0m, await f.TotalReservedAsync());
        var late = await ConfirmAsync(client, task, 5);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal(5m, await OnHandAsync(f.Database, reserve, f.Variant, StockStatus.Available));
    }

    [Fact]
    public async Task TwoLinesNeedingReplenishmentCreateTwoTasksWithConsecutiveNumbers()
    {
        var (f, reserve, _, _) = await ArrangeAsync(quantity: 1, picking: 0, reserve: 5);
        await using var _ = f;
        var second = await CreateVariantAsync(f.Factory, "V-REPLENISH-2", null, [12]);
        await f.StockAsync(reserve, 5, variant: second);
        var order = await f.ReservedOrderAsync([f.Line(2), f.Line(3, second)]);
        var released = await f.ReleaseAsync(order.Id);

        var dto = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal(("Pending", 5m, 0m), (dto.Status, dto.QuantityAwaiting, dto.QuantityShort));
        var numbers = await TaskNumbersAsync(f, released.Id);
        Assert.Equal(2, numbers.Count);
        Assert.Equal(2, numbers.Distinct().Count());
        Assert.Equal(
            [numbers[0][..^4] + "0001", numbers[0][..^4] + "0002"],
            numbers.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task CreatingAReplenishInTheConsumerPublishesOneWarehouseNotice()
    {
        // Host propio: se conecta al hub.
        await using var f = await OutboundFixture.CreateAsync(ownHost: true);
        var bin = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-01", allowsPicking: false);
        var second = await CreateVariantAsync(f.Factory, "V-NOTICE-2", null, [12]);
        await f.StockAsync(bin.Id, 5);
        await f.StockAsync(bin.Id, 5, variant: second);
        await ExecuteAsync(f.Database, "UPDATE wms.warehouses SET is_principal = true WHERE id = @w", ("w", f.WarehouseId));
        await f.SetRuleAsync("Shopify", "Auto", "Rules");
        var (hub, received) = await StartAsync(f.Factory, TenantId, SubjectId);
        await using var _hub = hub;
        await hub.InvokeAsync("Subscribe", WmsRealtimeTopics.WarehouseOf(f.WarehouseId), Ct);
        await WaitUntilDeliveredToTopicAsync(f.Factory, Guid.Parse(TenantId), f.WarehouseId, received);
        var order = f.UnseenOrder([f.Line(2), f.Line(3, second)]);

        // El worker del inventario libera, asigna y crea los dos Replenish en una sola transacción, sin petición HTTP.
        await f.ApplyCreatedAsync(order);

        await received.WaitForWarehouseAsync(f.WarehouseId);
        // Un segundo aviso, si existiera, llegaría dentro de la ventana del coalescer (1 s).
        await Task.Delay(1500, Ct);
        Assert.Equal(1, received.Warehouses().Count(id => id == f.WarehouseId));
        var outbound = await f.OutboundOfAsync(order.Id);
        Assert.Equal(2L, await ReplenishCountAsync(f, outbound!.Value.Id, "Ready"));
    }

    private static async Task<List<string>> TaskNumbersAsync(OutboundFixture f, Guid outboundId)
    {
        await using var connection = new Npgsql.NpgsqlConnection(f.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT number FROM wms.tasks WHERE type = 'Replenish' AND source_id = @s ORDER BY number", connection);
        command.Parameters.AddWithValue("s", outboundId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var numbers = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            numbers.Add(reader.GetString(0));
        }

        return numbers;
    }
}
