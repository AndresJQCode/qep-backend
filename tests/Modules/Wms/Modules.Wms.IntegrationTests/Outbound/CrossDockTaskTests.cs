using System.Net;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T8 §5.4 contra el esquema migrado y el ledger real: la tarea <c>CrossDock</c> lleva lo cruzado del muelle a una estación con su
/// asignación.</summary>
public sealed class CrossDockTaskTests
{
    /// <summary>Un pedido corto cubierto por una recepción, con su <c>CrossDock</c> reclamado por un operario del muelle.</summary>
    internal static async Task<(OutboundOrderDto Order, TaskDto Task, HttpClient Operator)> ClaimedAsync(CrossDockFixture f, decimal quantity)
    {
        var order = await f.ShortOrderAsync(quantity);
        await f.ReceiveAsync(quantity);
        var (_, client) = await SeedOperatorAsync(f.Outbound.Factory);
        return (order, await NextCrossDockAsync(f, client), client);
    }

    internal static async Task<TaskDto> NextCrossDockAsync(CrossDockFixture f, HttpClient client)
    {
        var task = await NextAsync(client, f.Outbound.WarehouseId);
        Assert.Equal("CrossDock", task.Type);
        return task;
    }

    internal static Task<HttpResponseMessage> ConfirmRawAsync(
        HttpClient client, TaskDto task, decimal quantity, Guid to, int line = 0, string? key = null, DateTimeOffset? at = null) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[line].Id}/confirm",
            new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = task.Lines[line].FromLocationId,
                toLocationId = to,
                quantity,
                occurredAt = at ?? DateTimeOffset.UtcNow,
                deviceId = Device,
            },
            key);

    internal static Task<HttpResponseMessage> ShortRawAsync(HttpClient client, TaskDto task, decimal found, int line = 0) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[line].Id}/short",
            new
            {
                leaseToken = task.LeaseToken,
                quantityFound = found,
                incidentType = "ShortMove",
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            });

    [Fact]
    public async Task ConfirmingACrossDockMovesToAPackingStationWithTheAllocation()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;

        var confirmed = await OkAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing));

        Assert.Equal(("Done", "Done"), (confirmed.Status, confirmed.Lines[0].LineStatus));
        Assert.Equal((0m, 5m), (await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving), await f.Outbound.ReservedAtAsync(f.Outbound.Packing)));
        Assert.Equal(5m, await OnHandAsync(f.Outbound.Database, f.Outbound.Packing, f.Variant, StockStatus.Available));
        Assert.Equal([5m], await RowsAtAsync(f.Outbound, order.OrderId, f.Outbound.Packing));
        Assert.Equal(
            "CrossDock",
            await ScalarAsync<string>(
                f.Outbound.Database, "SELECT reason FROM wms.stock_movements WHERE to_location_id = @l", ("l", f.Outbound.Packing)));
    }

    [Fact]
    public async Task ConfirmingToANonPackingLocationIs422()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (_, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;

        var response = await ConfirmRawAsync(client, task, 5m, f.Outbound.Bin);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.task.location_invalid", await CodeOfAsync(response));
        Assert.Equal(5m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));

        // Una estación bloqueada tampoco sirve.
        await ExecuteAsync(f.Outbound.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", f.Outbound.Packing));
        Assert.Equal("wms.task.location_invalid", await CodeOfAsync(await ConfirmRawAsync(client, task, 5m, f.Outbound.Packing)));
    }

    [Fact]
    public async Task APartialConfirmFollowsTheRestAtTheDock()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (order, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;

        var partial = await OkAsync(await ConfirmRawAsync(client, task, 2m, f.Outbound.Packing));

        Assert.Equal(("InProgress", 3m), (partial.Status, partial.Lines[0].QuantityRemaining));
        Assert.Equal([3m], await RowsAtAsync(f.Outbound, order.OrderId, f.Outbound.Setup.Receiving));
        // El pedido no cambia hasta que la tarea cierra (§5.4).
        var waiting = await f.Outbound.GetAsync(order.Id);
        Assert.Equal(("Pending", 5m, 0m), (waiting.Status, waiting.QuantityAwaiting, waiting.Lines[0].QuantityPicked));

        // La segunda lleva la fila que quedó en el muelle: sin seguir el resto, el ledger la rechazaría.
        await OkAsync(await ConfirmRawAsync(client, task, 3m, f.Outbound.Packing));

        Assert.Equal([2m, 3m], await RowsAtAsync(f.Outbound, order.OrderId, f.Outbound.Packing));
        Assert.Equal((0m, 5m), (await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving), await f.Outbound.ReservedAtAsync(f.Outbound.Packing)));
    }

    // D-15: el permiso es el del operario del muelle.
    [Fact]
    public async Task CrossDockWithoutPutawayPerformIs403()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (_, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        using var picker = CreateClient(f.Outbound.Factory, OperatorSubject, TenantId, WmsPermissions.DocumentRead, WmsPermissions.PickPerform);

        var response = await ConfirmRawAsync(picker, task, 5m, f.Outbound.Packing);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(5m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));
    }

    [Fact]
    public async Task CrossDockActionsAreIdempotentByKey()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (_, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        var (key, at) = (Guid.NewGuid().ToString(), DateTimeOffset.UtcNow);

        await OkAsync(await ConfirmRawAsync(client, task, 2m, f.Outbound.Packing, key: key, at: at));
        var again = await OkAsync(await ConfirmRawAsync(client, task, 2m, f.Outbound.Packing, key: key, at: at));

        Assert.Equal(3m, again.Lines[0].QuantityRemaining);
        Assert.Equal(2m, await f.Outbound.ReservedAtAsync(f.Outbound.Packing));
    }

    // §6.2: las acciones de otros tipos no aplican, y un faltante con algo encontrado no tiene a dónde llevarlo.
    [Fact]
    public async Task OtherActionsOverACrossDockAre422()
    {
        await using var f = await CrossDockFixture.CreateAsync();
        var (_, task, client) = await ClaimedAsync(f, 5m);
        using var _c = client;
        var body = new
        {
            leaseToken = task.LeaseToken,
            fromLocationId = task.Lines[0].FromLocationId,
            toLocationId = f.Outbound.Packing,
            locationId = task.Lines[0].FromLocationId,
            handlingUnitId = Guid.NewGuid(),
            quantity = 1m,
            quantityCounted = 1m,
            occurredAt = DateTimeOffset.UtcNow,
            deviceId = Device,
        };

        foreach (var action in new[] { "take", "pack", "count", "location-full" })
        {
            var response = await PostKeyedAsync(client, $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/{action}", body);
            Assert.Equal((action, "wms.task.invalid_transition"), (action, await CodeOfAsync(response)));
        }

        Assert.Equal("wms.task.invalid_transition", await CodeOfAsync(await DeliverRawAsync(client, task, f.Outbound.Packing)));
        Assert.Equal("wms.task.location_invalid", await CodeOfAsync(await ShortRawAsync(client, task, 2m)));
        Assert.Equal(5m, await f.Outbound.ReservedAtAsync(f.Outbound.Setup.Receiving));
    }
}
