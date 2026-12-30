using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>
/// Spec 913: cobrar por platos. Dos hamburguesas de 18.500 al 8 % y una limonada de 6.000 sin impuesto, entregadas, 43.000.
/// </summary>
public sealed class SplitChargeHandlerTests
{
    private static readonly string[] Seller = [PosPermissions.SaleCreate];

    private readonly RestaurantWorld _world = new();
    private readonly Guid _burger = Guid.CreateVersion7();
    private readonly Guid _lemonade = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CheckItemInput Item(Guid variantId, string name, decimal quantity, decimal price, int tax) =>
        new(variantId, variantId, "PLT-1", name, quantity, price, tax, null);

    private CheckItemInput[] Lunch() =>
        [Item(_burger, "Hamburguesa", 2m, 18_500m, 8), Item(_lemonade, "Limonada", 1m, 6_000m, 0)];

    private TableCheck Served(params CheckItemInput[] items) => Seed(items.Length == 0 ? Lunch() : items, serve: true);

    private TableCheck Seed(CheckItemInput[] items, bool serve, string currency = "COP")
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        var waiter = new MemberId(_world.WaiterId);
        var round = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), items, currency, TableCheck.FixedPrices, waiter, "Laura Gómez",
            RestaurantWorld.Now);
        if (serve)
        {
            foreach (var item in round.Items)
            {
                check.MarkItemServed(item.Id, waiter, RestaurantWorld.Now);
            }
        }

        return check;
    }

    private static ChargeItemRequest Of(TableCheck check, int position, decimal quantity) =>
        new(check.ActiveItems()[position].Id.Value, quantity);

    private ChargeTableCheckCommand Command(
        TableCheck check, CashSession session, decimal total, ChargeItemRequest[]? items = null, Guid? id = null) =>
        new(
            _world.TenantId, check.Id.Value, id ?? Guid.CreateVersion7(), session.Id.Value, total, 0m,
            [new("Card", total, null, null)], Items: items);

    private ChargeTableCheckHandler Handler(params string[] permissions) =>
        new(_world.Checkout(permissions), _world.Checks, _world.Costs, _world.Audit, _world.Realtime, _world.Members,
            _world.Modules, _world.Context(permissions), new ChargeTableCheckValidator());

    private Task<PosSaleCreation> ChargeAsync(ChargeTableCheckCommand command) => Handler(Seller).HandleAsync(command, Ct);

    private static string CodeOf(Exception error) => error switch
    {
        DomainException domain => domain.Code,
        ResourceNotFoundException notFound => notFound.Code,
        _ => error.GetType().Name,
    };

    private Task<TableCheckDetailDto> CancelAsync(Guid itemId) =>
        new CancelCheckItemHandler(
                _world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members,
                _world.Context(RestaurantPermissions.ItemCancel), _world.Clock,
                _world.Details(RestaurantPermissions.ItemCancel), new CancelCheckItemValidator())
            .HandleAsync(new CancelCheckItemCommand(_world.TenantId, itemId, "se cayó"), Ct);

    private Task<PosSaleResponse> VoidAsync(Guid saleId) =>
        new VoidPosSaleHandler(
                _world.Sales, _world.Sessions, _world.Checks, _world.UnitOfWork, _world.Audit, _world.SaleEvents,
                _world.Realtime, _world.Waiters, _world.Members, _world.Context(PosPermissions.SaleVoid), _world.Clock,
                _world.TenantClock, new VoidPosSaleValidator())
            .HandleAsync(new VoidPosSaleCommand(_world.TenantId, saleId, "Se cobró mal"), Ct);

    [Fact]
    public async Task CancellingTheLastUnpaidItemIsAuditedAsCharged()
    {
        var session = _world.OpenRegister();
        var check = Served();
        await ChargeAsync(Command(check, session, 37_000m, [Of(check, 0, 2m)]));
        var lemonade = check.ActiveItems()[1].Id.Value;
        _world.Audit.Entries.Clear();

        var detail = await CancelAsync(lemonade);

        Assert.Equal("Charged", detail.Status);
        Assert.Equal(
            [("restaurant.item.cancelled", "check_item"), ("restaurant.check.charged", "table_check")],
            _world.Audit.Entries.Select(entry => (entry.Action, entry.ResourceType)));
        Assert.Equal([$"cancelledItem:{lemonade}"], _world.Audit.Entries[1].ChangedFields);
    }

    [Fact]
    public async Task VoidingAPartialSaleOwesItsItemsAgain()
    {
        var session = _world.OpenRegister();
        var check = Served();
        var sale = await ChargeAsync(Command(check, session, 18_500m, [Of(check, 0, 1m)]));
        _world.Audit.Entries.Clear();
        _world.Realtime.Notices.Clear();
        var commits = _world.UnitOfWork.Commits;

        await VoidAsync(sale.Sale.Id);

        Assert.Equal((0m, 43_000m), (check.PaidTotal, check.RemainingTotal));
        var voided = Assert.Single(_world.Audit.Entries);
        Assert.Equal(("pos.sale.voided", $"check:{check.Id.Value}"), (voided.Action, Assert.Single(voided.ChangedFields)));
        var notice = Assert.Single(_world.Realtime.Notices);
        Assert.Equal(("floor", (Guid?)check.Id.Value, commits + 1, false), (notice.Topic, notice.CheckId, notice.Commits, notice.InTransaction));

        var again = await ChargeAsync(Command(check, session, 43_000m));

        Assert.NotEqual(sale.Sale.Id, again.Sale.Id);
        Assert.Equal(TableCheckStatus.Charged, check.Status);
    }

    [Fact]
    public async Task VoidingAfterTheTableClosedKeepsItClosed()
    {
        var session = _world.OpenRegister();
        var check = Served();
        var sale = await ChargeAsync(Command(check, session, 43_000m));
        _world.Audit.Entries.Clear();
        _world.Realtime.Notices.Clear();

        await VoidAsync(sale.Sale.Id);

        Assert.Equal((TableCheckStatus.Charged, 43_000m), (check.Status, check.PaidTotal));
        Assert.Empty(Assert.Single(_world.Audit.Entries).ChangedFields);
        Assert.Empty(_world.Realtime.Notices);
    }

    private ChargeTableCheckCommand ZeroCommand(
        TableCheck check, CashSession session, ChargeItemRequest[]? items = null) =>
        Command(check, session, 0m, items) with { Payments = [new("Cash", null, 0m, null)] };

    // Lo que queda de una cuenta ya pagada vale 0: cobrarlo la cierra y no es un descuento.
    [Fact]
    public async Task TheFreeRestOfAPaidCheckNeedsNoDiscountPermission()
    {
        var session = _world.OpenRegister();
        var check = Served(Item(_burger, "Hamburguesa", 1m, 18_500m, 8), Item(_lemonade, "Cortesía", 1m, 0m, 0));
        await ChargeAsync(Command(check, session, 18_500m, [Of(check, 0, 1m)]));

        var rest = await ChargeAsync(ZeroCommand(check, session));

        Assert.True(rest.Created);
        var line = Assert.Single(rest.Sale.Lines);
        Assert.Equal(("Cortesía", 1m, 0m), (line.Name, line.Quantity, rest.Sale.Total));
        Assert.Equal(TableCheckStatus.Charged, check.Status);
    }

    [Fact]
    public async Task AFreeItemAloneStillNeedsTheDiscountPermissionWhileSomethingIsOwed()
    {
        var session = _world.OpenRegister();
        var check = Served(Item(_burger, "Hamburguesa", 2m, 18_500m, 8), Item(_lemonade, "Cortesía", 1m, 0m, 0));
        await ChargeAsync(Command(check, session, 18_500m, [Of(check, 0, 1m)]));

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ChargeAsync(ZeroCommand(check, session, [Of(check, 1, 1m)])));

        Assert.Equal("pos.sale.discount_not_allowed", error.Code);
        Assert.Single(_world.Sales.Stored);
    }

    // Varias ventas parciales con redondeo, anulando la primera y no la última.
    [Fact]
    public async Task VoidingAnEarlierPartialSaleKeepsTheAmountsAddingUp()
    {
        var session = _world.OpenRegister();
        var check = Served(Item(_burger, "Torta", 1m, 33.33m, 0), Item(_lemonade, "Café", 1m, 10m, 0));
        (decimal Paid, decimal Owed) Balance() => (check.PaidTotal, check.RemainingTotal);

        var first = await ChargeAsync(Command(check, session, 16.67m, [Of(check, 0, 0.5m)]));
        Assert.Equal((16.67m, 26.66m), Balance());
        var second = await ChargeAsync(Command(check, session, 16.66m, [Of(check, 0, 0.5m)]));
        Assert.Equal((33.33m, 10m), Balance());

        await VoidAsync(first.Sale.Id);
        Assert.Equal((16.66m, 26.67m), Balance());

        var again = await ChargeAsync(Command(check, session, 16.67m, [Of(check, 0, 0.5m)]));
        Assert.Equal((33.33m, 10m), Balance());
        var last = await ChargeAsync(Command(check, session, 10m));

        Assert.Equal((43.33m, 0m), Balance());
        Assert.Equal(TableCheckStatus.Charged, check.Status);
        Assert.Equal(43.33m, second.Sale.Total + again.Sale.Total + last.Sale.Total);
    }

    [Fact]
    public async Task EachPersonGetsTheirOwnSale()
    {
        var session = _world.OpenRegister();
        var check = Served();
        var first = Command(check, session, 18_500m, [Of(check, 0, 1m)]);
        var second = Command(check, session, 24_500m);

        var one = await ChargeAsync(first);
        var two = await ChargeAsync(second);

        Assert.Equal(("POS-000001", "POS-000002"), (one.Sale.SaleNumber, two.Sale.SaleNumber));
        Assert.Equal([("Hamburguesa", 1m)], one.Sale.Lines.Select(line => (line.Name, line.Quantity)));
        Assert.Equal(
            [("Hamburguesa", 1m), ("Limonada", 1m)], two.Sale.Lines.Select(line => (line.Name, line.Quantity)));
        Assert.Equal(
            [[1m], [1m, 1m]],
            _world.SaleEvents.Created.Select(created => created.lines.Select(line => line.quantity).ToArray()));
        Assert.Equal(TableCheckStatus.Charged, check.Status);
        var charged = _world.Audit.Entries.Where(entry => entry.Action == "restaurant.check.charged").ToArray();
        Assert.Equal([$"sale:{first.Id}", "tip:0", "remaining:24500"], charged[0].ChangedFields);
        Assert.Equal([$"sale:{second.Id}", "tip:0"], charged[1].ChangedFields);
        Assert.Equal(["floor", "floor"], _world.Realtime.Notices.Select(notice => notice.Topic));
    }

    [Fact]
    public async Task ThePartialSalesAddUpToTheCheck()
    {
        var session = _world.OpenRegister();
        var check = Served(Item(_lemonade, "Torta", 1m, 33.33m, 0));

        var one = await ChargeAsync(Command(check, session, 16.67m, [Of(check, 0, 0.5m)]));
        var two = await ChargeAsync(Command(check, session, 16.66m, [Of(check, 0, 0.5m)]));

        Assert.Equal((16.67m, 16.66m), (one.Sale.Total, two.Sale.Total));
        Assert.Equal(check.Total, one.Sale.Total + two.Sale.Total);
        Assert.Equal(TableCheckStatus.Charged, check.Status);
    }

    // La repetición va antes que la cuenta: reintentar responde lo mismo aunque el plato ya esté pagado o la cuenta cerrada.
    [Fact]
    public async Task ARepeatOfAPartialChargeAnswersTheSameSale()
    {
        var session = _world.OpenRegister();
        var check = Served();
        var command = Command(check, session, 18_500m, [Of(check, 0, 1m)]);
        var first = await ChargeAsync(command);

        var whileOpen = await ChargeAsync(command);
        await ChargeAsync(Command(check, session, 24_500m));
        var afterClosing = await ChargeAsync(command);

        Assert.False(whileOpen.Created);
        Assert.False(afterClosing.Created);
        Assert.Equal((first.Sale.Id, first.Sale.Id), (whileOpen.Sale.Id, afterClosing.Sale.Id));
        Assert.Equal(2, _world.Sales.Stored.Count);
        Assert.Equal(43_000m, check.PaidTotal);
    }

    [Theory]
    [InlineData("other item")]
    [InlineData("other quantity")]
    [InlineData("without items")]
    [InlineData("with items")]
    public async Task TheSameIdWithOtherItemsConflicts(string changed)
    {
        var session = _world.OpenRegister();
        var check = Served();
        var chosen = new[] { Of(check, 0, 1m) };
        var command = changed == "with items"
            ? Command(check, session, 43_000m)
            : Command(check, session, 18_500m, chosen);
        await ChargeAsync(command);
        var other = changed switch
        {
            "other item" => command with { Items = [chosen[0] with { ItemId = Guid.CreateVersion7() }] },
            "other quantity" => command with { Items = [chosen[0] with { Quantity = 2m }] },
            "without items" => command with { Items = null },
            _ => command with { Items = chosen },
        };

        var error = await Assert.ThrowsAsync<PosDomainException>(() => ChargeAsync(other));

        Assert.Equal("pos.sale.id_conflict", error.Code);
        Assert.Single(_world.Sales.Stored);
    }

    [Theory]
    [InlineData("other check", "restaurant.check.not_found")]
    [InlineData("cancelled", "restaurant.item.already_cancelled")]
    [InlineData("already paid", "restaurant.split.item_already_paid")]
    [InlineData("not served", "restaurant.check.pending_items")]
    [InlineData("other currency", "restaurant.check.currency_mismatch")]
    [InlineData("whole total", "restaurant.check.total_changed")]
    public async Task ARejectedSelectionChangesNothing(string reason, string code)
    {
        var session = _world.OpenRegister(reason == "other currency" ? "USD" : "COP");
        var check = reason == "not served" ? Seed(Lunch(), serve: false) : Served();
        var lemonade = check.ActiveItems()[1].Id;
        ChargeItemRequest chosen = Of(check, 0, 1m);
        var total = 18_500m;
        switch (reason)
        {
            case "other check":
                chosen = chosen with { ItemId = Guid.CreateVersion7() };
                break;
            case "cancelled":
                check.CancelItem(lemonade, "se cayó", new MemberId(_world.WaiterId), RestaurantWorld.Now);
                chosen = new(lemonade.Value, 1m);
                total = 6_000m;
                break;
            case "already paid":
                check.Charge(
                    check.SelectForCharge([new CheckItemSelection(lemonade, 1m)], "COP", 6_000m),
                    new MemberId(_world.WaiterId), RestaurantWorld.Now);
                chosen = new(lemonade.Value, 1m);
                total = 6_000m;
                break;
            case "whole total":
                total = 43_000m;
                break;
        }

        var paid = check.PaidTotal;

        var error = await Assert.ThrowsAnyAsync<Exception>(() => ChargeAsync(Command(check, session, total, [chosen])));

        Assert.Equal(code, CodeOf(error));
        Assert.Empty(_world.Sales.Stored);
        Assert.Equal(0, _world.Numbers.Calls);
        Assert.Empty(_world.SaleEvents.Created);
        Assert.Empty(_world.Realtime.Notices);
        Assert.Equal((TableCheckStatus.Open, paid), (check.Status, check.PaidTotal));
    }

    [Theory]
    [InlineData("empty", "Items")]
    [InlineData("repeated", "Items")]
    [InlineData("zero", "Items[0].Quantity")]
    [InlineData("negative", "Items[0].Quantity")]
    [InlineData("three decimals", "Items[0].Quantity")]
    [InlineData("no id", "Items[0].ItemId")]
    public async Task AnInvalidSelectionMarksTheField(string reason, string field)
    {
        var session = _world.OpenRegister();
        var check = Served();
        var burger = Of(check, 0, 1m);
        ChargeItemRequest[] items = reason switch
        {
            "empty" => [],
            "repeated" => [burger, burger],
            "zero" => [burger with { Quantity = 0m }],
            "negative" => [burger with { Quantity = -1m }],
            "three decimals" => [burger with { Quantity = 0.001m }],
            _ => [burger with { ItemId = Guid.Empty }],
        };

        var error = await Assert.ThrowsAsync<ValidationException>(
            () => ChargeAsync(Command(check, session, 18_500m, items)));

        Assert.Equal(field, Assert.Single(error.Errors).PropertyName);
        Assert.Empty(_world.Sales.Stored);
    }

    [Fact]
    public async Task RegistersWithAndWithoutVatShareACheck()
    {
        var withVat = _world.OpenRegister();
        var check = Served();
        var one = await ChargeAsync(Command(check, withVat, 18_500m, [Of(check, 0, 1m)]));
        withVat.Close(100_000m, null, RestaurantWorld.Now);
        var withoutVat = _world.OpenRegister(chargesVat: false);

        var two = await ChargeAsync(Command(check, withoutVat, 24_500m));

        Assert.NotEqual(0m, one.Sale.TaxAmount);
        Assert.Equal(0m, two.Sale.TaxAmount);
        Assert.Equal(43_000m, one.Sale.Total + two.Sale.Total);
    }
}
