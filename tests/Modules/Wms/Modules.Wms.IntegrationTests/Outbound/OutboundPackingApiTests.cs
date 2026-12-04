using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.4 contra el esquema migrado y el ledger real: el pedido entregado en empaque tiene un solo <c>Pack</c>
/// (<c>OutboundPackPlanner</c>), que nace cuando el pedido llega a <c>Picked</c> y apunta a las filas sueltas de la estación.</summary>
public sealed class OutboundPackingApiTests
{
    // --- Lo que quedó en la base ---

    internal static async Task<IReadOnlyList<(Guid Id, string Status, int Lines)>> PacksAsync(OutboundFixture f, Guid outboundId)
    {
        await using var connection = new Npgsql.NpgsqlConnection(f.Database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            """
            SELECT t.id, t.status, (SELECT count(*) FROM wms.task_lines l WHERE l.task_id = t.id)::int
            FROM wms.tasks t WHERE t.type = 'Pack' AND t.source_id = @s ORDER BY t.number
            """,
            connection);
        command.Parameters.AddWithValue("s", outboundId);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var packs = new List<(Guid, string, int)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            packs.Add((reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return packs;
    }

    /// <summary>Un pedido de <paramref name="quantity"/> recogido entero y entregado en la estación: <c>Picked</c>, con su <c>Pack</c>.</summary>
    internal static async Task<(WmsSourceOrder Order, OutboundOrderDto Allocated)> PickedAsync(OutboundFixture f, decimal quantity)
    {
        var (order, allocated, pick, picker) = await ClaimedPickAsync(f, quantity, quantity);
        using var _p = picker;
        await OkAsync(await TakeRawAsync(picker, pick, 0, quantity));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        return (order, allocated);
    }

    [Fact]
    public async Task DeliveringTheLastPickCreatesOnePack()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var (order, allocated) = await PickedAsync(f, 5);

        var pack = Assert.Single(await PacksAsync(f, allocated.Id));
        Assert.Equal(("Ready", 1), (pack.Status, pack.Lines));
        Assert.Equal("Picked", (await f.GetAsync(allocated.Id)).Status);
        // La línea apunta a la fila suelta de la estación, con su cantidad, desde la estación y sin otro destino.
        Assert.Equal(
            $"{f.Packing}|{f.Packing}|5|Available|t|Pack",
            await ScalarAsync<string>(
                f.Database,
                """
                SELECT l.from_location_id::text || '|' || l.to_location_id::text || '|' || trim_scale(l.quantity_planned)::text || '|'
                       || l.stock_status || '|' || (r.location_id = @p AND r.handling_unit_id IS NULL AND r.status = 'Open')::text::char(1)
                       || '|' || t.type
                FROM wms.task_lines l JOIN wms.tasks t ON t.id = l.task_id JOIN wms.reservations r ON r.id = l.reservation_id
                WHERE t.id = @t AND r.demand_id = @o
                """,
                ("p", f.Packing),
                ("t", pack.Id),
                ("o", order.Id)));
    }

    [Fact]
    public async Task APartialDeliveryCreatesNoPack()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, pick, picker) = await ClaimedPickAsync(f, 5, 5);
        using var _p = picker;

        await OkAsync(await TakeRawAsync(picker, pick, 0, 2));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));

        Assert.Equal("Picking", (await f.GetAsync(allocated.Id)).Status);
        Assert.Empty(await PacksAsync(f, allocated.Id));
    }

    // --- T7a 1.8: abrir, empacar, desempacar y cerrar placas ---

    internal const string PackerSubject = "01900000-0000-7000-8000-000000000005";

    internal static Task<(Guid MemberId, HttpClient Client)> SeedPackerAsync(OutboundFixture f) =>
        SeedMemberAsync(f.Factory, PackerSubject, WmsPermissions.DocumentRead, WmsPermissions.PackPerform);

    /// <summary>Un pedido entregado en la estación con su <c>Pack</c> reclamado por un empacador.</summary>
    internal static async Task<(WmsSourceOrder Order, OutboundOrderDto Allocated, TaskDto Pack, HttpClient Packer)> ClaimedPackAsync(
        OutboundFixture f, decimal quantity)
    {
        var (order, allocated) = await PickedAsync(f, quantity);
        var (_, packer) = await SeedPackerAsync(f);
        var pack = await NextAsync(packer, f.WarehouseId);
        Assert.Equal("Pack", pack.Type);
        return (order, allocated, pack, packer);
    }

    internal static Task<HttpResponseMessage> OpenBoxRawAsync(HttpClient client, TaskDto task, Guid station, string? key = null) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/boxes",
            new { leaseToken = task.LeaseToken, locationId = station, occurredAt = DateTimeOffset.UtcNow, deviceId = Device },
            key);

    /// <summary>Abre una placa en la estación y devuelve la tarea y la placa nueva.</summary>
    internal static async Task<(TaskDto Task, Guid Box)> OpenBoxAsync(HttpClient client, TaskDto task, Guid station)
    {
        var known = task.HandlingUnits?.Select(unit => unit.Id).ToHashSet() ?? [];
        var response = await OpenBoxRawAsync(client, task, station);
        Assert.True(response.StatusCode == System.Net.HttpStatusCode.Created, await BodyAsync(response));
        var opened = await ReadAsync<TaskDto>(response);
        return (opened, opened.HandlingUnits!.Single(unit => !known.Contains(unit.Id)).Id);
    }

    internal static Task<HttpResponseMessage> PackRawAsync(
        HttpClient client, TaskDto task, int line, Guid box, decimal quantity, string? key = null) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[line].Id}/pack",
            new { leaseToken = task.LeaseToken, handlingUnitId = box, quantity, occurredAt = DateTimeOffset.UtcNow, deviceId = Device },
            key);

    internal static Task<HttpResponseMessage> UnpackRawAsync(HttpClient client, TaskDto task, int line, Guid box, decimal quantity) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/lines/{task.Lines[line].Id}/unpack",
            new { leaseToken = task.LeaseToken, handlingUnitId = box, quantity, occurredAt = DateTimeOffset.UtcNow, deviceId = Device });

    internal static Task<HttpResponseMessage> CloseBoxRawAsync(HttpClient client, TaskDto task, Guid box) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/boxes/{box}/close",
            new { leaseToken = task.LeaseToken, occurredAt = DateTimeOffset.UtcNow, deviceId = Device });

    internal static Task<decimal> InUnitAsync(OutboundFixture f, Guid box, string column = "on_hand") =>
        ScalarAsync<decimal>(
            f.Database,
            $"SELECT coalesce(sum({column}), 0) FROM wms.stock_balances WHERE handling_unit_id = @u",
            ("u", box));

    internal static Task<decimal> LooseAtAsync(OutboundFixture f, Guid location, string column = "on_hand") =>
        ScalarAsync<decimal>(
            f.Database,
            $"SELECT coalesce(sum({column}), 0) FROM wms.stock_balances WHERE location_id = @l AND handling_unit_id IS NULL",
            ("l", location));

    [Fact]
    public async Task PackingCarriesTheAllocationIntoTheBox()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);

        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 5));

        Assert.Equal((5m, 5m), (await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));
        Assert.Equal((0m, 0m), (await LooseAtAsync(f, f.Packing), await LooseAtAsync(f, f.Packing, "reserved")));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                f.Database, "SELECT count(*) FROM wms.reservations WHERE demand_id = @o AND status = 'Open' AND handling_unit_id = @u",
                ("o", order.Id), ("u", box)));
        // La línea queda hecha pero el Pack no cierra solo: cierra con finish.
        Assert.Equal(("Done", 5m, "InProgress"), (packed.Lines[0].LineStatus, packed.Lines[0].QuantityPacked, packed.Status));
        var unit = Assert.Single(packed.HandlingUnits!);
        Assert.Equal(("Building", f.Packing, 5m), (unit.Status, unit.LocationId, unit.Contents.Sum(content => content.Quantity)));
        Assert.Equal(5m, await f.TotalReservedAsync());
    }

    [Fact]
    public async Task APartialPackLeavesTheRestAllocatedLoose()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);

        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 2));

        Assert.Equal((2m, 2m), (await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));
        Assert.Equal((3m, 3m), (await LooseAtAsync(f, f.Packing), await LooseAtAsync(f, f.Packing, "reserved")));
        Assert.Equal(("Open", 3m, 2m), (packed.Lines[0].LineStatus, packed.Lines[0].QuantityRemaining, packed.Lines[0].QuantityPacked));

        // El resto sigue en la misma línea: se empaca sin otra.
        await OkAsync(await PackRawAsync(packer, packed, 0, box, 3));
        Assert.Equal((5m, 0m), (await InUnitAsync(f, box), await LooseAtAsync(f, f.Packing)));
    }

    [Fact]
    public async Task UnpackingFromABuildingBoxReturnsItLoose()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 5));

        var unpacked = await OkAsync(await UnpackRawAsync(packer, packed, 0, box, 2));

        Assert.Equal((3m, 3m), (await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));
        Assert.Equal((2m, 2m), (await LooseAtAsync(f, f.Packing), await LooseAtAsync(f, f.Packing, "reserved")));
        Assert.Equal(("Open", 3m, 2m), (unpacked.Lines[0].LineStatus, unpacked.Lines[0].QuantityPacked, unpacked.Lines[0].QuantityRemaining));
        Assert.Contains(
            "LineUnpacked",
            await ScalarAsync<string>(f.Database, "SELECT string_agg(kind, ',') FROM wms.task_events WHERE task_id = @t", ("t", pack.Id)),
            StringComparison.Ordinal);

        // Más de lo que la línea tiene en la placa no se saca.
        var tooMuch = await UnpackRawAsync(packer, unpacked, 0, box, 4);
        Assert.Equal("wms.task.quantity_exceeds_remaining", await CodeOfAsync(tooMuch));

        // Y lo devuelto se vuelve a empacar por la misma línea.
        await OkAsync(await PackRawAsync(packer, unpacked, 0, box, 2));
        Assert.Equal((5m, 0m), (await InUnitAsync(f, box), await LooseAtAsync(f, f.Packing)));
    }

    [Fact]
    public async Task ClosingAnEmptyBoxClosesTheUnit()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, empty) = await OpenBoxAsync(packer, pack, f.Packing);

        var closedEmpty = await OkAsync(await CloseBoxRawAsync(packer, opened, empty));
        Assert.Equal("Closed", await ScalarAsync<string>(f.Database, "SELECT status FROM wms.handling_units WHERE id = @u", ("u", empty)));
        Assert.DoesNotContain(closedEmpty.HandlingUnits!, unit => unit.Id == empty);

        var (second, box) = await OpenBoxAsync(packer, closedEmpty, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, second, 0, box, 1));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        Assert.Equal("Active", closed.HandlingUnits!.Single(unit => unit.Id == box).Status);

        // Una placa cerrada con saldo ya no recibe; una vacía cerrada, tampoco.
        Assert.Equal("wms.handling_unit.not_building", await CodeOfAsync(await PackRawAsync(packer, closed, 0, box, 1)));
        Assert.Equal("wms.handling_unit.closed", await CodeOfAsync(await PackRawAsync(packer, closed, 0, empty, 1)));
    }

    [Fact]
    public async Task NothingPackedCountsAsAvailable()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, _, pack, packer) = await ClaimedPackAsync(f, 6);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        await OkAsync(await PackRawAsync(packer, opened, 0, box, 4));

        // reservado = suelto en la estación + en placa = pedido; nada volvió a contar como disponible.
        Assert.Equal((2m, 4m, 6m), (await LooseAtAsync(f, f.Packing, "reserved"), await InUnitAsync(f, box, "reserved"), await f.TotalReservedAsync()));
        var other = await f.ReservedOrderAsync([f.Line(1)]);
        var released = await f.ReleaseAsync(other.Id);
        Assert.Equal("Short", (await f.AllocateAsync(released.Id, released.Version)).Status);
        Assert.NotEqual(order.Id, other.Id);
    }

    [Fact]
    public async Task PackActionsAreIdempotentByKey()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var key = Guid.NewGuid().ToString();
        var url = $"{TasksUrl()}/{opened.Id}/lines/{opened.Lines[0].Id}/pack";
        var body = new { leaseToken = opened.LeaseToken, handlingUnitId = box, quantity = 2, occurredAt = DateTimeOffset.UtcNow, deviceId = Device };

        var first = await PostKeyedAsync(packer, url, body, key);
        var again = await PostKeyedAsync(packer, url, body, key);

        Assert.Equal((System.Net.HttpStatusCode.OK, System.Net.HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        var (original, replayed) = (await ReadAsync<TaskDto>(first), await ReadAsync<TaskDto>(again));
        Assert.Equal((original.Version, original.Lines[0].QuantityPacked), (replayed.Version, replayed.Lines[0].QuantityPacked));
        Assert.Equal(2m, await InUnitAsync(f, box));
        Assert.Equal(
            1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.stock_movements WHERE reason = 'Pack'"));
    }

    [Fact]
    public async Task PackWithoutThePermissionIs403()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (_, picker) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _k = picker;

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await OpenBoxRawAsync(picker, pack, f.Packing)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await PackRawAsync(picker, pack, 0, Guid.NewGuid(), 1)).StatusCode);
    }

    [Fact]
    public async Task ConfirmOnAPackIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;

        var response = await PostKeyedAsync(
            packer,
            $"{TasksUrl()}/{pack.Id}/lines/{pack.Lines[0].Id}/confirm",
            new
            {
                leaseToken = pack.LeaseToken,
                fromLocationId = f.Packing,
                toLocationId = f.Packing,
                quantity = 1,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            });

        Assert.Equal("wms.task.invalid_transition", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ForeignTenantIs403OnEveryPackRoute()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        await SeedTenantAsync(f.Factory, OtherTenantId);
        // Revisión T7a #3: quien es de otro tenant (con el permiso de empacar en el suyo) llama la ruta del tenant dueño: 403, nunca 404.
        using var stranger = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, [.. AllPermissions, WmsPermissions.PackPerform]);
        var url = TasksUrl();
        var box = Guid.NewGuid();
        var token = pack.LeaseToken;
        (string Path, object Body)[] routes =
        [
            ($"{url}/{pack.Id}/boxes", new { leaseToken = token, locationId = f.Packing, occurredAt = DateTimeOffset.UtcNow, deviceId = Device }),
            ($"{url}/{pack.Id}/lines/{pack.Lines[0].Id}/pack", new { leaseToken = token, handlingUnitId = box, quantity = 1, occurredAt = DateTimeOffset.UtcNow, deviceId = Device }),
            ($"{url}/{pack.Id}/lines/{pack.Lines[0].Id}/unpack", new { leaseToken = token, handlingUnitId = box, quantity = 1, occurredAt = DateTimeOffset.UtcNow, deviceId = Device }),
            ($"{url}/{pack.Id}/boxes/{box}/close", new { leaseToken = token, occurredAt = DateTimeOffset.UtcNow, deviceId = Device }),
            ($"{url}/{pack.Id}/finish", new { leaseToken = token, occurredAt = DateTimeOffset.UtcNow, deviceId = Device }),
        ];

        foreach (var (path, body) in routes)
        {
            var response = await PostKeyedAsync(stranger, path, body);
            Assert.True(response.StatusCode == System.Net.HttpStatusCode.Forbidden, $"{path}: {(int)response.StatusCode}");
        }
    }

    // --- T7a 1.9: finish, ORDER_CHANGED y wms.outbound.packed.v1 ---

    internal static Task<HttpResponseMessage> FinishRawAsync(HttpClient client, TaskDto task, string? key = null) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{task.Id}/finish",
            new { leaseToken = task.LeaseToken, occurredAt = DateTimeOffset.UtcNow, deviceId = Device },
            key);

    internal static async Task<System.Text.Json.JsonElement> ProblemOfAsync(HttpResponseMessage response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    /// <summary>Todo el pedido en una placa cerrada: listo para terminar.</summary>
    internal static async Task<(WmsSourceOrder Order, OutboundOrderDto Allocated, TaskDto Pack, HttpClient Packer, Guid Box)> PackedAsync(
        OutboundFixture f, decimal quantity)
    {
        var (order, allocated, pack, packer) = await ClaimedPackAsync(f, quantity);
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, quantity));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        return (order, allocated, closed, packer, box);
    }

    [Fact]
    public async Task FinishWithLooseStockIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        Assert.False(packed.CanFinish);
        Assert.Contains("wms.pack.loose_stock_left", packed.FinishBlockers!);

        var response = await FinishRawAsync(packer, packed);

        Assert.Equal("wms.pack.loose_stock_left", await CodeOfAsync(response));
        Assert.Equal(2m, (await ProblemOfAsync(response)).GetProperty("quantity").GetDecimal());
    }

    [Fact]
    public async Task FinishWithAnOpenBoxIs422()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 5));
        Assert.Equal(["wms.pack.box_open"], packed.FinishBlockers!);

        var response = await FinishRawAsync(packer, packed);

        Assert.Equal("wms.pack.box_open", await CodeOfAsync(response));
        Assert.Equal(
            box, (await ProblemOfAsync(response)).GetProperty("handlingUnitIds").EnumerateArray().Single().GetGuid());
    }

    [Fact]
    public async Task FinishMarksTheOrderPackedAndPublishesTheEvent()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, claimed, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, claimed, f.Packing);
        var (withTwo, empty) = await OpenBoxAsync(packer, opened, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, withTwo, 0, box, 5));
        var pack = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        Assert.True(pack.CanFinish);

        var finished = await OkAsync(await FinishRawAsync(packer, pack));

        Assert.Equal("Done", finished.Status);
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal(("Packed", 5m), (outbound.Status, outbound.Lines[0].QuantityPacked));
        Assert.NotNull(outbound.PackedAt);
        Assert.Equal("Packed", Assert.Single(outbound.Lines[0].Allocations).Kind);
        // Una placa vacía que quedó abierta se cierra sola; la llena sigue Active, con la reserva adentro.
        Assert.Equal("Closed", await ScalarAsync<string>(f.Database, "SELECT status FROM wms.handling_units WHERE id = @u", ("u", empty)));
        Assert.Equal((5m, 5m), (await InUnitAsync(f, box), await InUnitAsync(f, box, "reserved")));
        // finish no toca el ledger.
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.stock_movements WHERE reason = 'Pack'"));
        var payload = await ScalarAsync<string>(
            f.Database, "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'wms.outbound.packed.v1'");
        using var json = System.Text.Json.JsonDocument.Parse(payload);
        var root = json.RootElement;
        Assert.Equal(
            (allocated.Id, order.Id, order.Number, false, 1),
            (root.GetProperty("outboundOrderId").GetGuid(), root.GetProperty("orderId").GetGuid(), root.GetProperty("orderNumber").GetString(),
             root.GetProperty("partial").GetBoolean(), root.GetProperty("handlingUnitCount").GetInt32()));
        var line = root.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal((5m, 5m), (line.GetProperty("requestedQty").GetDecimal(), line.GetProperty("packedQty").GetDecimal()));
        Assert.Equal(order.Version, root.GetProperty("orderVersion").GetInt64());
    }

    [Fact]
    public async Task APaymentMarkInQuotationsIsNotAnOrderChange()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, pack, packer, _) = await PackedAsync(f, 5);
        using var _p = packer;
        // Marcar el pago sube la versión del pedido sin tocar sus líneas.
        f.Orders.Update(order.Id, current => current with { Version = current.Version + 3 });

        await OkAsync(await FinishRawAsync(packer, pack));

        Assert.Equal("Packed", (await f.GetAsync(allocated.Id)).Status);
        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.incidents WHERE type = 'OrderChanged'"));
    }

    [Fact]
    public async Task ALineEditInQuotationsBlocksFinishWithOrderChanged()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, pack, packer, _) = await PackedAsync(f, 5);
        using var _p = packer;
        f.Orders.Update(order.Id, current => current with
        {
            Version = current.Version + 1,
            Lines = [.. current.Lines.Select(line => line with { Quantity = line.Quantity + 1 })],
        });

        var response = await FinishRawAsync(packer, pack);

        Assert.Equal("wms.outbound.order_changed", await CodeOfAsync(response));
        var problem = await ProblemOfAsync(response);
        Assert.Equal(order.Version + 1, problem.GetProperty("orderVersion").GetInt64());
        Assert.Equal(
            problem.GetProperty("incidentId").GetGuid(),
            await ScalarAsync<Guid>(f.Database, "SELECT id FROM wms.incidents WHERE type = 'OrderChanged' AND status = 'Open'"));
        Assert.Equal("Picked", (await f.GetAsync(allocated.Id)).Status);
        Assert.Equal("InProgress", (await GetAsync(f.Manager, pack.Id)).Status);
    }

    [Fact]
    public async Task OrderChangedIsSavedBeforeThe422AndNotDuplicated()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, _, pack, packer, _) = await PackedAsync(f, 5);
        using var _p = packer;
        f.Orders.Update(order.Id, current => current with
        {
            Version = current.Version + 1,
            Lines = [.. current.Lines.Select(line => line with { Quantity = line.Quantity - 1 })],
        });

        var first = await FinishRawAsync(packer, pack);
        var second = await FinishRawAsync(packer, pack);

        Assert.Equal(("wms.outbound.order_changed", "wms.outbound.order_changed"), (await CodeOfAsync(first), await CodeOfAsync(second)));
        Assert.Equal(
            (await ProblemOfAsync(first)).GetProperty("incidentId").GetGuid(),
            (await ProblemOfAsync(second)).GetProperty("incidentId").GetGuid());
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.incidents WHERE type = 'OrderChanged'"));
        var refreshed = await GetAsync(f.Manager, pack.Id);
        Assert.Contains("wms.outbound.order_changed", refreshed.FinishBlockers!);
    }

    [Fact]
    public async Task AcceptingOrderChangedLetsFinishPass()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, pack, packer, _) = await PackedAsync(f, 5);
        using var _p = packer;
        f.Orders.Update(order.Id, current => current with
        {
            Version = current.Version + 1,
            Lines = [.. current.Lines.Select(line => line with { Quantity = line.Quantity + 2 })],
        });
        var blocked = await FinishRawAsync(packer, pack);
        var incidentId = (await ProblemOfAsync(blocked)).GetProperty("incidentId").GetGuid();

        var resolved = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incidentId}/resolve", new { version = 1, resolution = "Accept" }, TestContext.Current.CancellationToken);
        Assert.True(resolved.IsSuccessStatusCode, await BodyAsync(resolved));

        await OkAsync(await FinishRawAsync(packer, pack));
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal(("Packed", false), (outbound.Status, outbound.SourceChanged));
        Assert.Equal(
            order.Version + 1,
            await ScalarAsync<long>(f.Database, "SELECT source_version FROM wms.outbound_orders WHERE id = @o", ("o", allocated.Id)));
    }

    // --- T7a 1.12: leer y etiquetar placas ---

    private sealed class FakeHandlingUnitLabels : IHandlingUnitLabelRenderer
    {
        public IReadOnlyList<HandlingUnitLabel>? Received { get; private set; }

        public Task<byte[]> RenderAsync(IReadOnlyList<HandlingUnitLabel> labels, CancellationToken ct)
        {
            Received = labels;
            return Task.FromResult("%PDF-1.7"u8.ToArray());
        }
    }

    [Fact]
    public async Task ByCodeFindsTheUnitAnd404sAnother()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, _, packer, box) = await PackedAsync(f, 2);
        using var _p = packer;
        var code = await ScalarAsync<string>(f.Database, "SELECT code FROM wms.handling_units WHERE id = @u", ("u", box));

        var found = await packer.GetAsync(
            $"{WmsUrl()}/handling-units/by-code?code={Uri.EscapeDataString(code)}", TestContext.Current.CancellationToken);
        var byId = await packer.GetAsync($"{WmsUrl()}/handling-units/{box}", TestContext.Current.CancellationToken);
        var missing = await packer.GetAsync(
            $"{WmsUrl()}/handling-units/by-code?code={Uri.EscapeDataString("HU:000000000000")}", TestContext.Current.CancellationToken);

        var unit = await ReadAsync<HandlingUnitDto>(found);
        Assert.Equal(
            (box, "Active", f.Packing, allocated.Id, order.Number, 2m),
            (unit.Id, unit.Status, unit.LocationId, unit.OutboundOrderId, unit.OrderNumber, unit.Contents.Sum(content => content.Quantity)));
        Assert.Equal(box, (await ReadAsync<HandlingUnitDto>(byId)).Id);
        Assert.Equal((System.Net.HttpStatusCode.NotFound, "wms.handling_unit.not_found"), (missing.StatusCode, await CodeOfAsync(missing)));
    }

    [Fact]
    public async Task GetUnitOfAnotherTenantIs403()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, _, packer, box) = await PackedAsync(f, 1);
        using var _p = packer;
        // Quien es de otro tenant y pide la placa por la ruta del tenant dueño recibe 403, nunca 404 (no confirma que exista).
        using var stranger = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);

        var byId = await stranger.GetAsync($"{WmsUrl()}/handling-units/{box}", TestContext.Current.CancellationToken);
        var labels = await stranger.PostAsJsonAsync(
            $"{WmsUrl()}/handling-units/labels", new { handlingUnitIds = new[] { box } }, TestContext.Current.CancellationToken);

        Assert.Equal((System.Net.HttpStatusCode.Forbidden, System.Net.HttpStatusCode.Forbidden), (byId.StatusCode, labels.StatusCode));
    }

    [Fact]
    public async Task LabelsNeedThePackPermission()
    {
        var renderer = new FakeHandlingUnitLabels();
        await using var f = await OutboundFixture.CreateAsync(services =>
        {
            services.RemoveAll<IHandlingUnitLabelRenderer>();
            services.AddSingleton<IHandlingUnitLabelRenderer>(renderer);
        });
        var (order, _, _, packer, box) = await PackedAsync(f, 1);
        using var _p = packer;
        var (_, picker) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _k = picker;
        var url = $"{WmsUrl()}/handling-units/labels";

        var denied = await picker.PostAsJsonAsync(url, new { handlingUnitIds = new[] { box } }, TestContext.Current.CancellationToken);
        var printed = await packer.PostAsJsonAsync(url, new { handlingUnitIds = new[] { box } }, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.True(printed.IsSuccessStatusCode, await BodyAsync(printed));
        Assert.Equal("application/pdf", printed.Content.Headers.ContentType!.MediaType);
        var label = Assert.Single(renderer.Received!);
        Assert.Equal((HandlingUnitCodeOf(box), order.Number, "Caja"), (label.Code, label.OrderNumber, label.Kind));
        Assert.Equal(
            "wms.handling_unit.invalid",
            await CodeOfAsync(await packer.PostAsJsonAsync(url, new { handlingUnitIds = new[] { Guid.NewGuid() } }, TestContext.Current.CancellationToken)));
    }

    private static string HandlingUnitCodeOf(Guid id) => Modules.Wms.Domain.Inventory.HandlingUnit.CodeOf(id);

    // --- T7a 1.11: cancelar con placas ---

    [Fact]
    public async Task CancellingAnOrderWithBoxesReleasesWithTheUnit()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        var current = await f.GetAsync(allocated.Id);

        var response = await f.CancelRawAsync(allocated.Id, current.Version);

        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        // Cada asignación se suelta en su clave: la de la placa en la placa, la suelta en la estación. Nada queda apartado ni se pierde.
        Assert.Equal((0m, 0m, 0m), (await InUnitAsync(f, box, "reserved"), await LooseAtAsync(f, f.Packing, "reserved"), await f.TotalReservedAsync()));
        Assert.Equal((3m, 2m), (await InUnitAsync(f, box), await LooseAtAsync(f, f.Packing)));
        Assert.Equal(
            0L,
            await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.reservations WHERE demand_id = @o AND status = 'Open'", ("o", order.Id)));
        // El Pack sin nada en la mano lo cierra el sistema: lo empacado queda Short (DA-35) y la tarea Done.
        Assert.Equal("Done", (await GetAsync(f.Manager, pack.Id)).Status);
        Assert.Equal("Cancelled", (await f.GetAsync(allocated.Id)).Status);
    }

    // --- T7a 1.10: faltante y sobrante en empaque ---

    internal static Task<long> CountTasksOfAsync(OutboundFixture f, Guid location) =>
        ScalarAsync<long>(
            f.Database,
            "SELECT count(*) FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id WHERE t.type = 'Count' AND l.from_location_id = @l",
            ("l", location));

    [Fact]
    public async Task APackShortReleasesCountsAndReallocates()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (order, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        // Hay otras 2 en el bin: la re-asignación las pide ahí (nunca otra vez en la estación).
        await f.StockAsync(f.Bin, 2);

        // En la estación sólo estaban las 3 que ya empacó: faltan 2.
        var shorted = await OkAsync(await ShortRawAsync(packer, packed, 0, 3, "PackShort"));

        Assert.Equal(("Short", 3m), (shorted.Lines[0].LineStatus, shorted.Lines[0].QuantityPacked));
        Assert.Equal("InProgress", shorted.Status);
        Assert.Equal(1L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.incidents WHERE type = 'PackShort'"));
        Assert.Equal(1L, await CountTasksOfAsync(f, f.Packing));
        // Lo que faltaba se soltó en la estación y se pidió en el bin; lo empacado sigue en la placa con su reserva.
        Assert.Equal((0m, 3m, 2m), (await LooseAtAsync(f, f.Packing, "reserved"), await InUnitAsync(f, box, "reserved"), await f.ReservedAtAsync(f.Bin)));
        Assert.Equal(5m, await f.TotalReservedAsync());
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal((3m, 5m), (outbound.Lines[0].QuantityPicked, outbound.Lines[0].QuantityAllocated));
        Assert.Contains((await PicksAsync(f, allocated.Id)), pick => pick.Status == "Ready");
        Assert.NotEqual(Guid.Empty, order.Id);
    }

    [Fact]
    public async Task ARepickAddsLinesToTheOpenPack()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        using var _p = packer;
        var (opened, box) = await OpenBoxAsync(packer, pack, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        await f.StockAsync(f.Bin, 2);
        await OkAsync(await ShortRawAsync(packer, packed, 0, 3, "PackShort"));
        var (_, picker) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _k = picker;

        var repick = await NextAsync(picker, f.WarehouseId);
        Assert.Equal("Pick", repick.Type);
        await OkAsync(await TakeRawAsync(picker, repick, 0, 2));
        await OkAsync(await DeliverRawAsync(picker, repick, f.Packing));

        var packs = await PacksAsync(f, allocated.Id);
        Assert.Equal(2, Assert.Single(packs).Lines);
        Assert.Equal("Picked", (await f.GetAsync(allocated.Id)).Status);
        var refreshed = await GetAsync(f.Manager, pack.Id);
        Assert.Equal(("Short", "Open", 2m), (refreshed.Lines[0].LineStatus, refreshed.Lines[1].LineStatus, refreshed.Lines[1].QuantityRemaining));
    }

    [Fact]
    public async Task APackOverCreatesACountOfTheStation()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, _, _, packer) = await ClaimedPackAsync(f, 2);
        using var _p = packer;
        object Body(Guid location) => new
        {
            warehouseId = f.WarehouseId,
            type = "PackOver",
            locationId = location,
            variantId = f.Variant,
            quantity = 1,
            note = "Sobró una unidad",
            occurredAt = DateTimeOffset.UtcNow,
            deviceId = Device,
        };

        var response = await PostKeyedAsync(packer, $"{WmsUrl()}/incidents", Body(f.Packing));

        Assert.True(response.StatusCode == System.Net.HttpStatusCode.Created, await BodyAsync(response));
        Assert.Equal(1L, await CountTasksOfAsync(f, f.Packing));
        // Sin Move de devolución: el ledger no tiene ese sobrante (D-21).
        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.tasks WHERE type = 'Move'"));
        // Fuera de una estación de empaque no se declara.
        Assert.Equal("wms.incident.type_not_allowed", await CodeOfAsync(await PostKeyedAsync(packer, $"{WmsUrl()}/incidents", Body(f.Bin))));
    }
}
