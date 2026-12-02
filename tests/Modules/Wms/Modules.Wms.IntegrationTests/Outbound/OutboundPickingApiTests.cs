using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T6 §5.6, §5.7 y §5.11 contra el esquema migrado y el ledger real: el pedido de salida asignado tiene un solo <c>Pick</c> abierto,
/// sincronizado con sus asignaciones (<c>OutboundPickPlanner</c>), y la mercancía viaja bin → mano → empaque con su asignación.</summary>
public sealed class OutboundPickingApiTests
{
    internal const string Device = "zebra-01";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Lo que quedó en la base ---

    internal static async Task<IReadOnlyList<(Guid Id, string Status, string? BlockedReason)>> PicksAsync(OutboundFixture f, Guid outboundId)
    {
        await using var connection = new Npgsql.NpgsqlConnection(f.Database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT id, status, blocked_reason FROM wms.tasks WHERE type = 'Pick' AND source_id = @s ORDER BY number",
            connection);
        command.Parameters.AddWithValue("s", outboundId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var picks = new List<(Guid, string, string?)>();
        while (await reader.ReadAsync(Ct))
        {
            picks.Add((reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return picks;
    }

    internal static Task<Guid> ReplenishIdAsync(OutboundFixture f, Guid outboundId) =>
        ScalarAsync<Guid>(
            f.Database,
            "SELECT id FROM wms.tasks WHERE type = 'Replenish' AND source_id = @s AND status = 'Ready' ORDER BY number LIMIT 1",
            ("s", outboundId));

    // --- HTTP del operario ---

    internal static async Task<(Guid MemberId, HttpClient Client)> SeedPickerAsync(OutboundFixture f, string subject = OperatorSubject) =>
        await SeedMemberAsync(
            f.Factory, subject, WmsPermissions.DocumentRead, WmsPermissions.PickPerform, WmsPermissions.PutawayPerform);

    internal static async Task<TaskDto> NextAsync(HttpClient client, Guid warehouseId)
    {
        var response = await NextRawAsync(client, warehouseId);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await ReadAsync<TaskDto>(response);
    }

    internal static async Task<HttpResponseMessage> PostKeyedAsync(HttpClient client, string url, object body, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    internal static Task<HttpResponseMessage> TakeRawAsync(
        HttpClient client, TaskDto task, int line, decimal quantity, Guid? lot = null, Guid? token = null) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[line].Id}/take",
            new
            {
                leaseToken = token ?? task.LeaseToken,
                fromLocationId = task.Lines[line].FromLocationId,
                lotId = lot,
                quantity,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            });

    internal static Task<HttpResponseMessage> DeliverRawAsync(HttpClient client, TaskDto task, Guid to, Guid? token = null) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/deliver",
            new { leaseToken = token ?? task.LeaseToken, toLocationId = to, occurredAt = DateTimeOffset.UtcNow, deviceId = Device });

    internal static async Task<TaskDto> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await ReadAsync<TaskDto>(response);
    }

    internal static async Task<string> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.GetProperty("code").GetString()!;
    }

    internal static async Task<TaskDto> ConfirmReplenishAsync(HttpClient client, TaskDto task, decimal quantity)
    {
        var response = await PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[0].Id}/confirm",
            new
            {
                leaseToken = task.LeaseToken,
                fromLocationId = task.Lines[0].FromLocationId,
                toLocationId = task.Lines[0].ToLocationId,
                quantity,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            });
        return await OkAsync(response);
    }

    /// <summary>Un pedido liberado y asignado, con <paramref name="stock"/> en el bin de picking.</summary>
    internal static async Task<(WmsSourceOrder Order, OutboundOrderDto Allocated)> AllocatedAsync(
        OutboundFixture f, decimal quantity, decimal stock)
    {
        if (stock > 0m)
        {
            await f.StockAsync(f.Bin, stock);
        }

        var order = await f.ReservedOrderAsync([f.Line(quantity)]);
        var released = await f.ReleaseAsync(order.Id);
        return (order, await f.AllocateAsync(released.Id, released.Version));
    }

    // --- T6c 3.2: el planificador ---

    [Fact]
    public async Task AllocatingCreatesOnePickWithLinesInPathOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var first = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-01");
        var second = await CreateVariantAsync(f.Factory, "V-PICK-2", null, [12]);
        await f.StockAsync(f.Bin, 3);
        await f.StockAsync(first.Id, 2, second);
        var order = await f.ReservedOrderAsync([f.Line(3), f.Line(2, second)]);
        var released = await f.ReleaseAsync(order.Id);

        var allocated = await f.AllocateAsync(released.Id, released.Version);

        Assert.Equal("Allocated", allocated.Status);
        var pick = Assert.Single(await PicksAsync(f, released.Id));
        Assert.Equal(("Ready", (string?)null), (pick.Status, pick.BlockedReason));
        var task = await GetAsync(f.Manager, pick.Id);
        Assert.Equal(("Pick", "OutboundOrder", released.Id, Guid.Empty), (task.Type, task.SourceType, task.SourceId, task.AssignedMemberId ?? Guid.Empty));
        // Por ruta: A-01-01 antes que A-01-02, sin destino (se escoge al entregar).
        Assert.Equal(
            [(first.Id, second, 2m), (f.Bin, f.Variant, 3m)],
            task.Lines.Select(line => (line.FromLocationId, line.VariantId, line.QuantityPlanned)));
        Assert.All(task.Lines, line => Assert.Null(line.ToLocationId));
    }

    [Fact]
    public async Task AllocatingTwiceAddsLinesToTheOpenPick()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated) = await AllocatedAsync(f, quantity: 8, stock: 5);
        Assert.Equal("Short", allocated.Status);
        var pick = Assert.Single(await PicksAsync(f, allocated.Id));
        var before = await GetAsync(f.Manager, pick.Id);
        Assert.Single(before.Lines);

        var other = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-03");
        await f.StockAsync(other.Id, 3);
        var again = await f.AllocateAsync(allocated.Id, allocated.Version);

        Assert.Equal("Allocated", again.Status);
        Assert.Equal(pick.Id, Assert.Single(await PicksAsync(f, allocated.Id)).Id);
        var after = await GetAsync(f.Manager, pick.Id);
        Assert.Equal([(f.Bin, 5m), (other.Id, 3m)], after.Lines.Select(line => (line.FromLocationId, line.QuantityPlanned)));
        Assert.True(after.Version > before.Version);
    }

    [Fact]
    public async Task APickWaitsBlockedWhileTheOrderHasAnOpenReplenish()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var reserve = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-01", allowsPicking: false);
        await f.StockAsync(reserve.Id, 5);

        var (_, allocated) = await AllocatedAsync(f, quantity: 8, stock: 3);

        Assert.Equal("Pending", allocated.Status);
        var pick = Assert.Single(await PicksAsync(f, allocated.Id));
        Assert.Equal(("Blocked", "WaitingReplenishment"), (pick.Status, pick.BlockedReason));
        var task = await GetAsync(f.Manager, pick.Id);
        Assert.Equal([(f.Bin, 3m)], task.Lines.Select(line => (line.FromLocationId, line.QuantityPlanned)));
        // Bloqueado: nadie lo recibe con «siguiente».
        var (_, picker) = await SeedMemberAsync(f.Factory, OperatorSubject, WmsPermissions.DocumentRead, WmsPermissions.PickPerform);
        using var _p = picker;
        Assert.Equal(HttpStatusCode.NoContent, (await NextRawAsync(picker, f.WarehouseId)).StatusCode);
    }

    [Fact]
    public async Task AClosedReplenishAddsItsStockAsPickLines()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var reserve = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-01", allowsPicking: false);
        await f.StockAsync(reserve.Id, 5);
        var (_, allocated) = await AllocatedAsync(f, quantity: 8, stock: 3);
        var (_, mover) = await SeedOperatorAsync(f.Factory);
        using var _m = mover;
        var replenish = await NextAsync(mover, f.WarehouseId);
        Assert.Equal("Replenish", replenish.Type);

        await ConfirmReplenishAsync(mover, replenish, 5);

        var pick = Assert.Single(await PicksAsync(f, allocated.Id));
        Assert.Equal(("Ready", (string?)null), (pick.Status, pick.BlockedReason));
        var task = await GetAsync(f.Manager, pick.Id);
        Assert.Equal([(f.Bin, 3m), (f.Bin, 5m)], task.Lines.Select(line => (line.FromLocationId, line.QuantityPlanned)));
        Assert.Equal("Allocated", (await f.GetAsync(allocated.Id)).Status);
    }

    [Fact]
    public async Task ACancelledReplenishUnblocksThePickWithWhatItHas()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var reserve = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-01", allowsPicking: false);
        await f.StockAsync(reserve.Id, 5);
        var (_, allocated) = await AllocatedAsync(f, quantity: 8, stock: 3);
        // Sin otra reserva de donde reponer: la re-asignación no encuentra nada y el pedido queda Short.
        await ExecuteAsync(f.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @l", ("l", reserve.Id));
        var replenishId = await ReplenishIdAsync(f, allocated.Id);
        var version = (await GetAsync(f.Manager, replenishId)).Version;

        await ActionAsync(f.Manager, replenishId, "cancel", new { reason = "no hay stock", version });

        var pick = Assert.Single(await PicksAsync(f, allocated.Id));
        Assert.Equal(("Ready", (string?)null), (pick.Status, pick.BlockedReason));
        Assert.Equal([3m], (await GetAsync(f.Manager, pick.Id)).Lines.Select(line => line.QuantityPlanned));
        Assert.Equal(("Short", 5m), ((await f.GetAsync(allocated.Id)).Status, (await f.GetAsync(allocated.Id)).QuantityShort));
    }

    [Fact]
    public async Task AnOrderAllInReserveGetsItsPickWhenTheFirstReplenishArrives()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var reserve = await CreateBinAsync(f.Manager, f.WarehouseId, "R", "R-01-01", allowsPicking: false);
        await f.StockAsync(reserve.Id, 5);
        var (_, allocated) = await AllocatedAsync(f, quantity: 5, stock: 0);
        // Sin nada en picking no hay línea que darle: el Pick no existe todavía.
        Assert.Empty(await PicksAsync(f, allocated.Id));
        var (_, mover) = await SeedOperatorAsync(f.Factory);
        using var _m = mover;

        await ConfirmReplenishAsync(mover, await NextAsync(mover, f.WarehouseId), 5);

        var pick = Assert.Single(await PicksAsync(f, allocated.Id));
        Assert.Equal("Ready", pick.Status);
        Assert.Equal([(f.Bin, 5m)], (await GetAsync(f.Manager, pick.Id)).Lines.Select(line => (line.FromLocationId, line.QuantityPlanned)));
    }

    [Fact]
    public async Task OnlyOneOpenPickPerOrder()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated) = await AllocatedAsync(f, quantity: 2, stock: 2);
        Assert.Single(await PicksAsync(f, allocated.Id));

        // Un segundo Pick abierto del mismo pedido es un defecto: el índice lo frena y el guardado lo dice como tal, no como 409.
        await using var scope = f.Factory.Services.CreateAsyncScope();
        var tasks = scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>();
        tasks.Add(WarehouseTask.CreatePick(
            OutboundFixture.Tenant,
            "TSK-DUP-0001",
            new WarehouseId(f.WarehouseId),
            new OwnerId(f.Setup.OwnerId),
            [WarehouseTaskLine.CreatePick(f.Variant, null, new LocationId(f.Bin), 1m, null)],
            allocated.Id,
            null,
            DateTimeOffset.UtcNow));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct));
        Assert.Contains("open pick", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APickBeyondOneHundredLinesContinuesInTheNextPick()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await f.StockAsync(f.Bin, 101);
        var order = await f.ReservedOrderAsync([.. Enumerable.Range(0, 101).Select(_ => f.Line(1))]);
        var released = await f.ReleaseAsync(order.Id);

        await f.AllocateAsync(released.Id, released.Version);

        var first = Assert.Single(await PicksAsync(f, released.Id));
        Assert.Equal(WarehouseTask.MaxLines, (await GetAsync(f.Manager, first.Id)).Lines.Count);

        // Al entregar todo el primero, su cierre crea el siguiente con lo que no cupo.
        var (_, picker) = await SeedPickerAsync(f);
        using var _p = picker;
        var task = await NextAsync(picker, f.WarehouseId);
        for (var line = 0; line < task.Lines.Count; line++)
        {
            await OkAsync(await TakeRawAsync(picker, task, line, 1));
        }

        Assert.Equal("Done", (await OkAsync(await DeliverRawAsync(picker, task, f.Packing))).Status);
        var picks = await PicksAsync(f, released.Id);
        Assert.Equal(2, picks.Count);
        Assert.Equal(("Done", "Ready"), (picks[0].Status, picks[1].Status));
        Assert.Single((await GetAsync(f.Manager, picks[1].Id)).Lines);
    }

    [Fact]
    public async Task ReleasingToAWarehouseWithoutPackingIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await ExecuteAsync(f.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @l", ("l", f.Packing));
        var order = await f.ReservedOrderAsync([f.Line(2)]);

        var response = await f.ReleaseRawAsync(order.Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.outbound.warehouse_invalid", await CodeOfAsync(response));
        Assert.Null(await f.OutboundOfAsync(order.Id));
    }

    [Fact]
    public async Task AutoReleaseToAWarehouseWithoutPackingStaysPending()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await ExecuteAsync(f.Database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @l", ("l", f.Packing));
        await f.StockAsync(f.Bin, 5);
        await f.SetRuleAsync("Shopify", "Auto", "Rules", f.WarehouseId);
        var order = f.UnseenOrder([f.Line(5)]);

        await f.ApplyCreatedAsync(order);

        // Se libera (la reserva del inventario básico no se frena) pero no se asigna: queda Pending para el supervisor.
        var outbound = await f.OutboundOfAsync(order.Id);
        Assert.NotNull(outbound);
        Assert.Equal("Pending", outbound.Value.Status);
        Assert.Equal("", await f.ReservationsAsync(order.Id, located: true));
        Assert.Empty(await PicksAsync(f, outbound.Value.Id));
    }

    [Fact]
    public async Task AwaitingReplenishmentIgnoresPickLines()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var (_, allocated) = await AllocatedAsync(f, quantity: 3, stock: 3);

        // La línea del Pick apunta a la asignación, pero está en picking: no espera reposición (V-10).
        Assert.Single(await PicksAsync(f, allocated.Id));
        var dto = await f.GetAsync(allocated.Id);
        Assert.Equal([("Pickable", f.Bin)], dto.Lines[0].Allocations.Select(allocation => (allocation.Kind, allocation.LocationId)));
    }

    [Fact]
    public async Task AnOldPodWarehouseWithoutHandlingGetsItWhenThePickIsCreated()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await ExecuteAsync(
            f.Database,
            "UPDATE wms.warehouses SET handling_location_id = NULL WHERE id = @w; DELETE FROM wms.locations WHERE id = @h",
            ("w", f.WarehouseId),
            ("h", f.Handling));

        var (_, allocated) = await AllocatedAsync(f, quantity: 2, stock: 2);

        Assert.Single(await PicksAsync(f, allocated.Id));
        var handling = await ScalarAsync<Guid>(
            f.Database, "SELECT handling_location_id FROM wms.warehouses WHERE id = @w", ("w", f.WarehouseId));
        Assert.Equal(
            "Handling",
            await ScalarAsync<string>(f.Database, "SELECT role FROM wms.locations WHERE id = @h", ("h", handling)));
    }
}
