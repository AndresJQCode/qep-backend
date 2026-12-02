using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPackingApiTests;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.10 (D-17, D-18, D-19) contra el esquema migrado y el ledger real: el empacador escanea un producto B donde la línea espera A; el
/// ledger se corrige a lo que pasó, nace la novedad <c>WrongItemPicked</c> ligada al <c>Pick</c> y su operario, y una sola <c>Exchange</c> devuelve B y
/// trae A.</summary>
public sealed class OutboundWrongItemApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static Task<HttpResponseMessage> WrongItemRawAsync(
        HttpClient client, TaskDto pack, int line, Guid variant, decimal quantity, bool toControl = false, Guid? lot = null) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{pack.Id}/lines/{pack.Lines[line].Id}/wrong-item",
            new WrongItemTaskLineRequest(
                pack.LeaseToken!.Value, "7701234567890", variant, lot, quantity, toControl, "Llegó otro producto", null, DateTimeOffset.UtcNow, Device));

    /// <summary>Un pedido de 5 de A recogido del bin y entregado en la estación, con el <c>Pack</c> reclamado, y <paramref name="stockOfB"/> de B en
    /// el mismo bin del pick.</summary>
    private static async Task<(OutboundOrderDto Allocated, TaskDto Pack, HttpClient Packer, Guid VariantB, Guid PickId)> ArrangeAsync(
        OutboundFixture f, decimal stockOfB)
    {
        var variantB = await CreateVariantAsync(f.Factory, "V2", null, [12]);
        if (stockOfB > 0m)
        {
            await f.StockAsync(f.Bin, stockOfB, variantB);
        }

        var (_, allocated, pack, packer) = await ClaimedPackAsync(f, 5);
        var pickId = Assert.Single(await PicksAsync(f, allocated.Id)).Id;
        return (allocated, pack, packer, variantB, pickId);
    }

    private static Task<decimal> BalanceAsync(OutboundFixture f, Guid location, Guid variant, string column = "on_hand", string status = "Available") =>
        ScalarAsync<decimal>(
            f.Database,
            $"""
            SELECT coalesce(sum({column}), 0) FROM wms.stock_balances
            WHERE location_id = @l AND variant_id = @v AND handling_unit_id IS NULL AND status = @s
            """,
            ("l", location),
            ("v", variant),
            ("s", status));

    private static async Task<TaskDto> ExchangeOfAsync(OutboundFixture f, Guid outboundId) =>
        await GetAsync(
            f.Manager,
            await ScalarAsync<Guid>(f.Database, "SELECT id FROM wms.tasks WHERE type = 'Exchange' AND source_id = @s", ("s", outboundId)));

    private static Task<HttpResponseMessage> ConfirmExchangeRawAsync(HttpClient client, TaskDto exchange, int line, decimal quantity) =>
        PostKeyedAsync(
            client,
            $"{TasksUrl()}/{exchange.Id}/lines/{exchange.Lines[line].Id}/confirm",
            new
            {
                leaseToken = exchange.LeaseToken,
                fromLocationId = exchange.Lines[line].FromLocationId,
                toLocationId = exchange.Lines[line].ToLocationId,
                quantity,
                occurredAt = DateTimeOffset.UtcNow,
                deviceId = Device,
            });

    private static async Task<IncidentDto> WrongItemIncidentAsync(OutboundFixture f)
    {
        var id = await ScalarAsync<Guid>(f.Database, "SELECT id FROM wms.incidents WHERE type = 'WrongItemPicked'");
        var response = await f.Manager.GetAsync($"{WmsUrl()}/incidents/{id}", Ct);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<IncidentDto>(Ct))!;
    }

    [Fact]
    public async Task AWrongItemFixesTheLedgerAndCreatesOneExchange()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 5);
        using var _p = packer;

        var reported = await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));

        // El ledger dice lo que pasó: 2 de A volvieron al bin con su asignación y 2 de B están en la estación, libres.
        Assert.Equal((3m, 3m), (await LooseAtAsync(f, f.Packing, "reserved"), await BalanceAsync(f, f.Packing, f.Variant)));
        Assert.Equal((2m, 2m), (await BalanceAsync(f, f.Bin, f.Variant), await BalanceAsync(f, f.Bin, f.Variant, "reserved")));
        Assert.Equal((2m, 0m), (await BalanceAsync(f, f.Packing, variantB), await BalanceAsync(f, f.Packing, variantB, "reserved")));
        Assert.Equal(3m, await BalanceAsync(f, f.Bin, variantB));
        Assert.Equal(5m, await f.TotalReservedAsync());
        // La línea del Pack no cambia de planeado.
        Assert.Equal(("Open", 5m, 5m), (reported.Lines[0].LineStatus, reported.Lines[0].QuantityPlanned, reported.Lines[0].QuantityRemaining));

        // Una sola Exchange, publicada: devolver B (sin asignación) y traer A (con la asignación de A, que está en el bin).
        var exchange = await ExchangeOfAsync(f, allocated.Id);
        Assert.Equal(("Exchange", "Ready", 2), (exchange.Type, exchange.Status, exchange.Lines.Count));
        Assert.Equal((variantB, f.Packing, f.Bin, 2m), (exchange.Lines[0].VariantId!.Value, exchange.Lines[0].FromLocationId, exchange.Lines[0].ToLocationId!.Value, exchange.Lines[0].QuantityPlanned));
        Assert.Equal((f.Variant, f.Bin, f.Packing, 2m), (exchange.Lines[1].VariantId!.Value, exchange.Lines[1].FromLocationId, exchange.Lines[1].ToLocationId!.Value, exchange.Lines[1].QuantityPlanned));
        Assert.Equal(
            "f|t",
            await ScalarAsync<string>(
                f.Database,
                """
                SELECT string_agg((l.reservation_id IS NOT NULL)::text::char(1), '|' ORDER BY l.position)
                FROM wms.task_lines l WHERE l.task_id = @t
                """,
                ("t", exchange.Id)));
        Assert.Equal(
            exchange.Id,
            await ScalarAsync<Guid>(f.Database, "SELECT follow_up_task_id FROM wms.incidents WHERE type = 'WrongItemPicked' AND status = 'Open'"));
        // La asignación que la Exchange va a traer no recibe además una línea de Pick.
        Assert.Single(await PicksAsync(f, allocated.Id));

        // La misma variante no es un producto equivocado.
        Assert.Equal("wms.task.not_a_wrong_item", await CodeOfAsync(await WrongItemRawAsync(packer, reported, 0, f.Variant, 1)));
    }

    // Revisión de seguridad: la variante escaneada tiene que ser del catálogo del tenant, como en POST /incidents. Una de otro tenant o una que no
    // existe no deja novedad, conteo, Exchange ni movimiento.
    [Fact]
    public async Task AWrongItemOfAnUnknownOrForeignVariantIsRejected()
    {
        await using var f = await OutboundFixture.CreateAsync();
        await SeedTenantAsync(f.Factory, OtherTenantId);
        var foreign = await CreateVariantAsync(f.Factory, "V9", null, [12], tenantId: OtherTenantId);
        var (allocated, pack, packer, _, _) = await ArrangeAsync(f, 0);
        using var _p = packer;
        var movements = await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.stock_movements");

        foreach (var variant in new[] { foreign, Guid.NewGuid() })
        {
            var response = await WrongItemRawAsync(packer, pack, 0, variant, 2);
            Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("wms.profile.variant_unknown", await CodeOfAsync(response));
        }

        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.incidents"));
        Assert.Equal(0L, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.tasks WHERE type IN ('Count', 'Exchange')"));
        Assert.Equal(movements, await ScalarAsync<long>(f.Database, "SELECT count(*) FROM wms.stock_movements"));
        Assert.Equal(5m, await LooseAtAsync(f, f.Packing, "reserved"));
        Assert.NotEqual(Guid.Empty, allocated.Id);
    }

    [Fact]
    public async Task TheWrongItemIncidentNamesThePickAndItsOperator()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, pack, packer, variantB, pickId) = await ArrangeAsync(f, 5);
        using var _p = packer;

        await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));

        var incident = await WrongItemIncidentAsync(f);
        var picker = await ScalarAsync<Guid>(
            f.Database, "SELECT member_id FROM wms.task_events WHERE task_id = @t AND kind = 'LineTaken' ORDER BY recorded_at DESC LIMIT 1", ("t", pickId));
        var packerMember = await ScalarAsync<Guid>(
            f.Database, "SELECT claimed_by_member_id FROM wms.tasks WHERE id = @t", ("t", pack.Id));
        Assert.Equal(("WrongItemPicked", "Open"), (incident.Type, incident.Status));
        Assert.Equal((pickId, f.Bin, variantB), (incident.SourceTaskId!.Value, incident.LocationId!.Value, incident.VariantId!.Value));
        Assert.Equal((picker, packerMember), (incident.PickedBy!.Value, incident.ReportedBy));
        Assert.False(string.IsNullOrWhiteSpace(incident.PickedByName));
        Assert.Equal(2m, incident.ActualQty);
        Assert.Contains(f.Variant.ToString(), incident.Note!, StringComparison.Ordinal);
        Assert.Equal(["Accept"], incident.AllowedResolutions);
        Assert.NotNull(incident.FollowUpTaskId);
    }

    [Fact]
    public async Task AWrongItemWithDoubtReturnsToQuarantine()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var locations = await ListLocationsAsync(f.Manager, f.WarehouseId);
        var created = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{f.WarehouseId}/locations",
            new LocationRequest(locations.Single(location => location.Code == "A").Id, "CUA-01", "Bin", "Quarantine", false, false, null, null, null, 0, null),
            Ct);
        Assert.True(created.IsSuccessStatusCode, await BodyAsync(created));
        var quarantine = (await created.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 5);
        using var _p = packer;

        await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2, toControl: true));

        var exchange = await ExchangeOfAsync(f, allocated.Id);
        Assert.Equal((f.Packing, quarantine), (exchange.Lines[0].FromLocationId, exchange.Lines[0].ToLocationId!.Value));
        var (_, returner) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _r = returner;
        var claimed = await NextAsync(returner, f.WarehouseId);
        Assert.Equal(exchange.Id, claimed.Id);

        await OkAsync(await ConfirmExchangeRawAsync(returner, claimed, 0, 2));

        // «Pasando por control»: B queda en cuarentena, no disponible.
        Assert.Equal((2m, 0m), (await BalanceAsync(f, quarantine, variantB, status: "Quarantine"), await BalanceAsync(f, f.Packing, variantB)));
    }

    [Fact]
    public async Task AWrongItemWithoutLedgerOriginOnlyBringsTheRightOne()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 0);
        using var _p = packer;

        await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));

        // D-18: sólo vuelve A; B no se inventa en ninguna clave.
        Assert.Equal((2m, 3m), (await BalanceAsync(f, f.Bin, f.Variant, "reserved"), await LooseAtAsync(f, f.Packing, "reserved")));
        Assert.Equal((0m, 0m), (await BalanceAsync(f, f.Packing, variantB), await BalanceAsync(f, f.Bin, variantB)));
        var exchange = await ExchangeOfAsync(f, allocated.Id);
        var line = Assert.Single(exchange.Lines);
        Assert.Equal((f.Variant, f.Bin, f.Packing), (line.VariantId!.Value, line.FromLocationId, line.ToLocationId!.Value));
        var incident = await WrongItemIncidentAsync(f);
        Assert.Contains("desconocido", incident.Note!, StringComparison.Ordinal);
        Assert.NotNull(incident.VerificationTaskId);
        // Conteos ciegos del bin del pick y de la estación, de B.
        Assert.Equal(1L, await CountTasksOfAsync(f, f.Bin));
        Assert.Equal(1L, await CountTasksOfAsync(f, f.Packing));
    }

    [Fact]
    public async Task FinishingTheExchangeResolvesTheIncidentAndThePackGoesOn()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 5);
        using var _p = packer;
        var reported = await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));
        var (_, returner) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _r = returner;
        var exchange = await NextAsync(returner, f.WarehouseId);
        Assert.Equal("Exchange", exchange.Type);

        var half = await OkAsync(await ConfirmExchangeRawAsync(returner, exchange, 0, 2));
        var done = await OkAsync(await ConfirmExchangeRawAsync(returner, half, 1, 2));

        Assert.Equal("Done", done.Status);
        var incident = await WrongItemIncidentAsync(f);
        Assert.Equal(("Resolved", "Accept"), (incident.Status, incident.Resolution));
        // A volvió a la estación con su asignación; B, al bin. La línea del Pack sigue igual: no hace falta otra.
        Assert.Equal((5m, 5m), (await LooseAtAsync(f, f.Packing, "reserved"), await BalanceAsync(f, f.Packing, f.Variant)));
        Assert.Equal((0m, 5m), (await BalanceAsync(f, f.Packing, variantB), await BalanceAsync(f, f.Bin, variantB)));
        Assert.Equal(1, Assert.Single(await PacksAsync(f, allocated.Id)).Lines);

        var (opened, box) = await OpenBoxAsync(packer, reported, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 5));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        await OkAsync(await FinishRawAsync(packer, closed));
        Assert.Equal("Packed", (await f.GetAsync(allocated.Id)).Status);
    }

    [Fact]
    public async Task AShortExchangeBringReleasesAndReallocates()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var other = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-03");
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 5);
        using var _p = packer;
        await f.StockAsync(other.Id, 2);
        await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));
        var (_, returner) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _r = returner;
        var exchange = await NextAsync(returner, f.WarehouseId);
        var half = await OkAsync(await ConfirmExchangeRawAsync(returner, exchange, 0, 2));

        // A tampoco estaba en el bin: faltante en la línea «traer».
        var shorted = await OkAsync(await ShortRawAsync(returner, half, 1, 0, "ShortMove"));

        Assert.Equal(("Done", "Short"), (shorted.Status, shorted.Lines[1].LineStatus));
        // La asignación se soltó del bin y se pidió en el otro; la novedad queda abierta para el supervisor.
        Assert.Equal((0m, 2m), (await BalanceAsync(f, f.Bin, f.Variant, "reserved"), await BalanceAsync(f, other.Id, f.Variant, "reserved")));
        Assert.Equal(5m, await f.TotalReservedAsync());
        Assert.Equal("Open", (await WrongItemIncidentAsync(f)).Status);
        var outbound = await f.GetAsync(allocated.Id);
        Assert.Equal((3m, 5m), (outbound.Lines[0].QuantityPicked, outbound.Lines[0].QuantityAllocated));
        Assert.Contains(await PicksAsync(f, allocated.Id), pick => pick.Status == "Ready");
        Assert.Equal(1L, await CountTasksOfAsync(f, f.Bin));
    }

    [Fact]
    public async Task FinishIsBlockedWhileAWrongItemIsOpen()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var other = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-03");
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 5);
        using var _p = packer;
        await f.StockAsync(other.Id, 2);
        var reported = await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));
        Assert.Contains("wms.task.blocked_by_incident", reported.FinishBlockers!);
        var (_, returner) = await SeedPickerAsync(f, SecondOperatorSubject);
        using var _r = returner;
        var exchange = await NextAsync(returner, f.WarehouseId);
        var half = await OkAsync(await ConfirmExchangeRawAsync(returner, exchange, 0, 2));
        await OkAsync(await ShortRawAsync(returner, half, 1, 0, "ShortMove"));
        // El repick trae las 2 que faltan desde el otro bin y el empacador termina de empacar.
        var repick = await NextAsync(returner, f.WarehouseId);
        Assert.Equal("Pick", repick.Type);
        await OkAsync(await TakeRawAsync(returner, repick, 0, 2));
        await OkAsync(await DeliverRawAsync(returner, repick, f.Packing));
        var (opened, box) = await OpenBoxAsync(packer, reported, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 5));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        var incidentId = (await WrongItemIncidentAsync(f)).Id;

        var blocked = await FinishRawAsync(packer, closed);

        Assert.Equal("wms.task.blocked_by_incident", await CodeOfAsync(blocked));
        Assert.Equal(incidentId, (await ProblemOfAsync(blocked)).GetProperty("incidentIds").EnumerateArray().Single().GetGuid());
        // El supervisor acepta a mano (sin Exchange terminada) y el empaque sigue.
        var accepted = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incidentId}/resolve", new { version = (await WrongItemIncidentAsync(f)).Version, resolution = "Accept" }, Ct);
        Assert.True(accepted.IsSuccessStatusCode, await BodyAsync(accepted));
        await OkAsync(await FinishRawAsync(packer, closed));
        Assert.Equal("Packed", (await f.GetAsync(allocated.Id)).Status);
    }

    /// <summary>Los <c>Putaway</c> de devolución del pedido: variante, origen y cantidad de su línea.</summary>
    private static Task<string> ReturnPutawaysAsync(OutboundFixture f, Guid outboundId) =>
        ScalarAsync<string>(
            f.Database,
            """
            SELECT coalesce(string_agg(l.variant_id::text || '|' || l.from_location_id::text || '|' || trim_scale(l.quantity_planned)::text, ','), '')
            FROM wms.tasks t JOIN wms.task_lines l ON l.task_id = t.id
            WHERE t.type = 'Putaway' AND t.source_type = 'OutboundOrder' AND t.source_id = @s
            """,
            ("s", outboundId));

    // Revisión final T7 G2: cancelar la Exchange no deja la asignación de A abierta en el bin sin nadie que la traiga: se suelta y se re-asigna (un
    // Pick nuevo la trae al mismo Pack). Y B, libre en la estación, vuelve por un Putaway de devolución (B3).
    [Fact]
    public async Task CancellingTheExchangeReallocatesAAndReturnsB()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var other = await CreateBinAsync(f.Manager, f.WarehouseId, "A", "A-01-03");
        var (allocated, pack, packer, variantB, pickId) = await ArrangeAsync(f, 5);
        using var _p = packer;
        await f.StockAsync(other.Id, 2);
        await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));
        var exchange = await ExchangeOfAsync(f, allocated.Id);

        var cancelled = await ActionRawAsync(f.Manager, exchange.Id, "cancel", new { reason = "No hay quién la haga", version = exchange.Version });

        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        // Como el faltante de la línea «traer»: no se vuelve a pedir al mismo bin; el repick sale del otro.
        Assert.Contains(await PicksAsync(f, allocated.Id), pick => pick.Id != pickId && pick.Status == "Ready");
        Assert.Equal((0m, 2m), (await BalanceAsync(f, f.Bin, f.Variant, "reserved"), await BalanceAsync(f, other.Id, f.Variant, "reserved")));
        Assert.Equal(5m, await f.TotalReservedAsync());
        Assert.Equal($"{variantB}|{f.Packing}|2", await ReturnPutawaysAsync(f, allocated.Id));
    }

    // B3: cancelar sólo la línea «devolver B» deja a B con su Putaway de devolución; la línea «traer» sigue.
    [Fact]
    public async Task CancellingTheReturnLineOfAnExchangeReturnsBByPutaway()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 5);
        using var _p = packer;
        await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));
        var exchange = await ExchangeOfAsync(f, allocated.Id);

        var cancelled = await ActionRawAsync(
            f.Manager, exchange.Id, $"lines/{exchange.Lines[0].Id}/cancel", new { reason = "B se queda para revisar", version = exchange.Version });

        Assert.True(cancelled.IsSuccessStatusCode, await BodyAsync(cancelled));
        Assert.Equal($"{variantB}|{f.Packing}|2", await ReturnPutawaysAsync(f, allocated.Id));
        Assert.Equal("Open", (await GetAsync(f.Manager, exchange.Id)).Lines[1].LineStatus);
    }

    // G2: el supervisor acepta a mano la novedad con la Exchange abierta. A sigue en el bin, asignada al pedido: finish no termina sin ella.
    [Fact]
    public async Task FinishIsBlockedWhileAnOrderRowIsOutsideTheStations()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (allocated, pack, packer, variantB, _) = await ArrangeAsync(f, 5);
        using var _p = packer;
        var reported = await OkAsync(await WrongItemRawAsync(packer, pack, 0, variantB, 2));
        var (opened, box) = await OpenBoxAsync(packer, reported, f.Packing);
        var packed = await OkAsync(await PackRawAsync(packer, opened, 0, box, 3));
        var closed = await OkAsync(await CloseBoxRawAsync(packer, packed, box));
        var incident = await WrongItemIncidentAsync(f);
        var accepted = await f.Manager.PostAsJsonAsync(
            $"{WmsUrl()}/incidents/{incident.Id}/resolve", new { version = incident.Version, resolution = "Accept" }, Ct);
        Assert.True(accepted.IsSuccessStatusCode, await BodyAsync(accepted));

        var blocked = await FinishRawAsync(packer, closed);

        Assert.Equal("wms.outbound.invalid_transition", await CodeOfAsync(blocked));
        Assert.Contains("wms.outbound.invalid_transition", (await GetAsync(packer, pack.Id)).FinishBlockers!);
        Assert.NotEqual("Packed", (await f.GetAsync(allocated.Id)).Status);
    }
}
