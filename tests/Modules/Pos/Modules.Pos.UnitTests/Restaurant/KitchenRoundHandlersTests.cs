using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 907: enviar comandas, cancelar platos y leer la cuenta. Hamburguesa a 18.500 y Limonada a 6.000.</summary>
public sealed class KitchenRoundHandlersTests
{
    private readonly RestaurantWorld _world = new();
    private readonly PosProductRef _burger;
    private readonly PosProductRef _lemonade;

    public KitchenRoundHandlersTests()
    {
        _burger = _world.Products.Add("HAM-1", "Hamburguesa", 18_500m, 8, tenantId: _world.TenantId);
        _lemonade = _world.Products.Add("LIM-1", "Limonada", 6_000m, 8, tenantId: _world.TenantId);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SendKitchenRoundHandler Sending(params string[] permissions) =>
        new(_world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Waiters, _world.Members, _world.Products,
            _world.Settings, _world.Categories, _world.DefaultCurrency, _world.PriceRounding, _world.Context(permissions),
            _world.Clock, _world.Details(permissions), new SendKitchenRoundValidator());

    private GetTableCheckHandler Reading(params string[] permissions) =>
        new(_world.Checks, _world.Context(permissions), _world.Details(permissions));

    private CancelCheckItemHandler Cancelling(params string[] permissions) =>
        new(_world.Checks, _world.UnitOfWork, _world.Audit, _world.Realtime, _world.Members, _world.Context(permissions),
            _world.Clock, _world.Details(permissions), new CancelCheckItemValidator());

    private Task<TableCheckDetailDto> CancelAsync(Guid itemId, string? reason) =>
        Cancelling(RestaurantPermissions.ItemCancel)
            .HandleAsync(new CancelCheckItemCommand(_world.TenantId, itemId, reason), Ct);

    private Task<KitchenRoundSending> SendAsync(Guid checkId, Guid roundId, params KitchenRoundItemRequest[] items) =>
        Sending(RestaurantPermissions.TableServe)
            .HandleAsync(new SendKitchenRoundCommand(_world.TenantId, checkId, roundId, items), Ct);

    private Task<TableCheckDetailDto> ReadAsync(Guid checkId) =>
        Reading(RestaurantPermissions.TableRead).HandleAsync(new GetTableCheckQuery(_world.TenantId, checkId), Ct);

    private TableCheck Seed()
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        return check;
    }

    private KitchenRoundItemRequest Burger(decimal quantity = 2m, string? note = "sin cebolla") =>
        new(_burger.VariantId, quantity, note);

    private KitchenRoundItemRequest Lemonade(decimal quantity = 1m) => new(_lemonade.VariantId, quantity, null);

    private void ReleaseAll(TableCheck check)
    {
        foreach (var item in check.Rounds.SelectMany(round => round.Items))
        {
            check.CancelItem(item.Id, "se fueron", new MemberId(_world.WaiterId), RestaurantWorld.Now);
        }

        check.Release(new MemberId(_world.WaiterId), RestaurantWorld.Now);
    }

    [Fact]
    public async Task SendingAnswersTheWholeCheck()
    {
        var check = Seed();
        var roundId = Guid.CreateVersion7();

        var sending = await SendAsync(check.Id.Value, roundId, Burger(note: "  sin cebolla "), Lemonade());

        Assert.True(sending.Created);
        var detail = sending.Check;
        Assert.Equal(
            (check.Id.Value, check.TableId, "Mesa 1", 3, "Open", "Laura Gómez", true, "COP", 43_000m),
            (detail.Id, detail.TableId, detail.TableName, detail.GuestCount, detail.Status, detail.WaiterName, detail.HasItems,
                detail.Currency, detail.Total));
        var round = Assert.Single(detail.Rounds);
        Assert.Equal((roundId, "Laura Gómez", RestaurantWorld.Now), (round.Id, round.WaiterName, round.SentAt));
        Assert.Equal(TimeSpan.FromHours(-5), round.SentAtLocal.Offset);
        var burger = round.Items[0];
        Assert.Equal(
            (_burger.VariantId, "Hamburguesa", 2m, 18_500m, 37_000m, "sin cebolla", "Sent"),
            (burger.VariantId, burger.ProductName, burger.Quantity, burger.UnitPrice, burger.LineTotal, burger.Note,
                burger.Status));
        Assert.Null(burger.CancelReason);
        Assert.Null(burger.CancelledAtLocal);
        Assert.Null(round.Items[1].Note);
        Assert.Equal(1, _world.UnitOfWork.Commits);
    }

    // Spec 913: con una hamburguesa pagada faltan 24.500, y la sugerida sale sólo de lo que falta.
    [Theory]
    [InlineData(true, 1_712.96, 2_312)]
    [InlineData(false, 1_850, 2_450)]
    public async Task TheCheckShowsWhatIsPaidAndWhatIsLeft(bool chargesVat, double perUnit, int suggested)
    {
        var water = _world.Products.Add("AGU-1", "Agua", 6_000m, 0, tenantId: _world.TenantId);
        _world.OpenRegister(chargesVat: chargesVat);
        var check = Seed();
        await SendAsync(
            check.Id.Value, Guid.CreateVersion7(), Burger(), new KitchenRoundItemRequest(water.VariantId, 1m, null));
        var items = check.ActiveItems();
        foreach (var item in items)
        {
            check.MarkItemServed(item.Id, new MemberId(_world.WaiterId), RestaurantWorld.Now);
        }

        check.Charge(
            check.SelectForCharge([new CheckItemSelection(items[0].Id, 1m)], "COP", 18_500m),
            new MemberId(_world.WaiterId), RestaurantWorld.Now);

        var detail = await ReadAsync(check.Id.Value);

        Assert.Equal((18_500m, 24_500m, (decimal)suggested), (detail.PaidTotal, detail.RemainingTotal, detail.SuggestedTipAmount));
        var burger = detail.Rounds[0].Items[0];
        Assert.Equal(
            (1m, 1m, 18_500m, (decimal)perUnit),
            (burger.PaidQuantity, burger.RemainingQuantity, burger.RemainingTotal, burger.SuggestedTipPerUnit));
        var drink = detail.Rounds[0].Items[1];
        Assert.Equal((0m, 1m, 6_000m), (drink.PaidQuantity, drink.RemainingQuantity, drink.RemainingTotal));
    }

    // Una cuenta cobrada antes de dividir la cuenta no guardó lo pagado: se lee pagada por su estado.
    [Fact]
    public async Task AChargedCheckWithoutPaymentsShowsAsPaid()
    {
        var check = Seed();
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger());
        // Como la deja la base: sólo el estado cambió.
        typeof(TableCheck).GetProperty(nameof(TableCheck.Status))!.SetValue(check, TableCheckStatus.Charged);

        var detail = await ReadAsync(check.Id.Value);

        Assert.Equal((37_000m, 0m, 0m), (detail.PaidTotal, detail.RemainingTotal, detail.SuggestedTipAmount));
        var burger = detail.Rounds[0].Items[0];
        Assert.Equal((2m, 0m, 0m), (burger.PaidQuantity, burger.RemainingQuantity, burger.RemainingTotal));
    }

    // Dos hamburguesas de 18.500 al 8 % y un agua de 6.000 sin impuesto: 43.000, base 40.259,26.
    [Theory]
    [InlineData("no register", 10, 4_025)]
    [InlineData("register without VAT", 10, 4_300)]
    [InlineData("no register", 5, 2_012)]
    [InlineData("no rounds", 10, 0)]
    public async Task TheCheckCarriesTheSuggestedTip(string scenario, int percentage, int suggested)
    {
        var water = _world.Products.Add("AGU-1", "Agua", 6_000m, 0, tenantId: _world.TenantId);
        var check = Seed();
        if (percentage != 10)
        {
            var settings = RestaurantSettings.CreateDefault(_world.TenantId);
            settings.ChangeSuggestedTip(percentage, RestaurantWorld.Now);
            _world.Settings.Stored.Add(settings);
        }

        if (scenario == "register without VAT")
        {
            _world.OpenRegister(chargesVat: false);
        }

        if (scenario != "no rounds")
        {
            await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger(), new(water.VariantId, 1m, null));
        }

        var detail = await ReadAsync(check.Id.Value);

        Assert.Equal(
            (false, (decimal)percentage, (decimal)suggested),
            (detail.BillRequested, detail.SuggestedTipPercentage, detail.SuggestedTipAmount));
    }

    [Fact]
    public async Task SendingFixesTheCatalogPrice()
    {
        var check = Seed();
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger());

        _world.Products.Replace(_burger with
        {
            Name = "Hamburguesa doble",
            Prices = new Dictionary<string, decimal> { ["COP"] = 25_000m },
        });
        var detail = await ReadAsync(check.Id.Value);

        var item = Assert.Single(Assert.Single(detail.Rounds).Items);
        Assert.Equal(("Hamburguesa", 18_500m, 37_000m), (item.ProductName, item.UnitPrice, detail.Total));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplayingARoundNeitherSavesNorAudits(bool released)
    {
        var check = Seed();
        var roundId = Guid.CreateVersion7();
        await SendAsync(check.Id.Value, roundId, Burger(), Lemonade());
        _world.Products.Replace(_burger with { IsActive = false });
        if (released)
        {
            ReleaseAll(check);
        }

        var replay = await SendAsync(check.Id.Value, roundId, Burger(), Lemonade());

        Assert.False(replay.Created);
        Assert.Equal(released ? "Released" : "Open", replay.Check.Status);
        Assert.Single(replay.Check.Rounds);
        Assert.Equal(1, _world.UnitOfWork.SaveCalls);
        Assert.Single(_world.Audit.Entries);
    }

    [Fact]
    public async Task TheSameIdWithOtherItemsIsAConflict()
    {
        var check = Seed();
        var roundId = Guid.CreateVersion7();
        await SendAsync(check.Id.Value, roundId, Burger());

        var error = await Assert.ThrowsAsync<PosDomainException>(() => SendAsync(check.Id.Value, roundId, Burger(3m)));

        Assert.Equal("restaurant.check.id_conflict", error.Code);
        Assert.Equal(1, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task UnavailableProductsAreAllNamed()
    {
        var check = Seed();
        var inactive = _world.Products.Add("INA-1", "Sopa", 9_000m, 8, active: false, tenantId: _world.TenantId);
        var unpriced = _world.Products.Add("USD-1", "Vino", null, 8, priceUsd: 10m, tenantId: _world.TenantId);

        var error = await Assert.ThrowsAsync<CheckItemException>(() => SendAsync(
            check.Id.Value, Guid.CreateVersion7(), Lemonade(), new(inactive.VariantId, 1m, null),
            new(unpriced.VariantId, 1m, null), new(Guid.CreateVersion7(), 1m, null)));

        Assert.Equal("restaurant.item.product_unavailable", error.Code);
        Assert.Equal(
            ["items[1].variantId", "items[2].variantId", "items[3].variantId"],
            error.FieldErrors.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(check.Rounds);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
        Assert.Empty(_world.Audit.Entries);
    }

    [Fact]
    public async Task TheCurrencyOfTheFirstRoundIsKept()
    {
        var check = Seed();
        _world.Products.Replace(_burger with
        {
            Prices = new Dictionary<string, decimal> { ["COP"] = 18_500m, ["USD"] = 5m },
        });
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger());
        _world.DefaultCurrency = new FakeTenantDefaultCurrency("USD");

        var second = await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger());

        Assert.Equal(("COP", 74_000m), (second.Check.Currency, second.Check.Total));
    }

    [Fact]
    public async Task ASentRoundOnAReleasedCheckIsClosed()
    {
        var check = Seed();
        check.Release(new MemberId(_world.WaiterId), RestaurantWorld.Now);

        var error = await Assert.ThrowsAsync<PosDomainException>(
            () => SendAsync(check.Id.Value, Guid.CreateVersion7(), new KitchenRoundItemRequest(Guid.CreateVersion7(), 1m, null)));

        Assert.Equal("restaurant.check.closed", error.Code);
    }

    [Fact]
    public async Task MoreThanTwoHundredActiveItemsAreInvalid()
    {
        var check = Seed();
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), [.. Enumerable.Range(0, 199).Select(_ => Lemonade())]);

        var error = await Assert.ThrowsAsync<ValidationException>(
            () => SendAsync(check.Id.Value, Guid.CreateVersion7(), Lemonade(), Lemonade()));

        Assert.Equal("Items", Assert.Single(error.Errors).PropertyName);
        Assert.True((await SendAsync(check.Id.Value, Guid.CreateVersion7(), Lemonade())).Created);
    }

    [Fact]
    public async Task InvalidItemsAreRejected()
    {
        var check = Seed();
        KitchenRoundItemRequest[]?[] invalid =
        [
            null,
            [],
            [Lemonade(0m)],
            [Lemonade(-1m)],
            [Lemonade(100_000m)],
            [Lemonade(1.001m)],
            [new(Guid.Empty, 1m, null)],
            [null!],
            [Burger(note: new string('a', 201))],
            [Burger(note: "a\0b")],
            [.. Enumerable.Range(0, 201).Select(_ => Lemonade())],
        ];

        foreach (var items in invalid)
        {
            await Assert.ThrowsAsync<ValidationException>(() => Sending(RestaurantPermissions.TableServe)
                .HandleAsync(new SendKitchenRoundCommand(_world.TenantId, check.Id.Value, Guid.CreateVersion7(), items), Ct));
        }

        await Assert.ThrowsAsync<ValidationException>(() => SendAsync(check.Id.Value, Guid.Empty, Lemonade()));
        Assert.Empty(check.Rounds);
        // El largo se mide sin los espacios de los lados.
        Assert.True((await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger(note: $"  {new string('a', 200)}  "))).Created);
    }

    [Fact]
    public async Task AnUnknownCheckIsNotFound()
    {
        _world.SeedFloor();

        var sent = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => SendAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), Lemonade()));
        var read = await Assert.ThrowsAsync<ResourceNotFoundException>(() => ReadAsync(Guid.CreateVersion7()));

        Assert.Equal("restaurant.check.not_found", sent.Code);
        Assert.Equal("restaurant.check.not_found", read.Code);
    }

    [Fact]
    public async Task WithoutThePermissionItIsForbidden()
    {
        var id = Guid.CreateVersion7();

        await Assert.ThrowsAsync<RequestForbiddenException>(() => Sending(RestaurantPermissions.TableRead)
            .HandleAsync(new SendKitchenRoundCommand(_world.TenantId, id, id, [Lemonade()]), Ct));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Reading(RestaurantPermissions.TableServe)
            .HandleAsync(new GetTableCheckQuery(_world.TenantId, id), Ct));

        Assert.Equal(0, _world.Floors.Reads + _world.Checks.Reads);
    }

    [Fact]
    public async Task ARoundIsAuditedOnce()
    {
        var check = Seed();
        var roundId = Guid.CreateVersion7();

        await SendAsync(check.Id.Value, roundId, Burger(), Lemonade());

        var entry = Assert.Single(_world.Audit.Entries);
        Assert.Equal(
            ("restaurant.round.sent", "kitchen_round", roundId.ToString()), (entry.Action, entry.ResourceType, entry.ResourceId));
        Assert.Equal([$"check:{check.Id.Value}", "items:2"], entry.ChangedFields);
    }

    [Fact]
    public async Task ARenamedTableShowsItsCurrentName()
    {
        var check = Seed();
        var floor = _world.Floors.Stored[0];
        floor.Replace(
            Layout([
                Table("Terraza 9", 3m, 3m) with { Id = floor.Tables[0].Id },
                Table("Mesa 2", 6m, 3m) with { Id = floor.Tables[1].Id },
            ]),
            new HashSet<Guid> { check.TableId },
            RestaurantWorld.Now);

        Assert.Equal("Terraza 9", (await ReadAsync(check.Id.Value)).TableName);

        check.Release(new MemberId(_world.WaiterId), RestaurantWorld.Now);
        Assert.Equal("Mesa 1", (await ReadAsync(check.Id.Value)).TableName);
    }

    [Fact]
    public async Task CancellingAnswersTheWholeCheck()
    {
        var check = Seed();
        var sending = await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger(), Lemonade());

        var detail = await CancelAsync(sending.Check.Rounds[0].Items[0].Id, "  cliente cambió ");

        Assert.Equal((check.Id.Value, 6_000m, "Mesa 1"), (detail.Id, detail.Total, detail.TableName));
        var burger = detail.Rounds[0].Items[0];
        Assert.Equal(
            ("Cancelled", "cliente cambió", (DateTimeOffset?)RestaurantWorld.Now, 37_000m),
            (burger.Status, burger.CancelReason, burger.CancelledAt, burger.LineTotal));
        Assert.Equal(TimeSpan.FromHours(-5), burger.CancelledAtLocal!.Value.Offset);
        Assert.Equal("Sent", detail.Rounds[0].Items[1].Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AMissingReasonAnswersItsCode(string? reason)
    {
        var check = Seed();
        var sending = await SendAsync(check.Id.Value, Guid.CreateVersion7(), Lemonade());

        var error = await Assert.ThrowsAsync<CheckItemException>(
            () => CancelAsync(sending.Check.Rounds[0].Items[0].Id, reason));

        Assert.Equal("restaurant.item.reason_required", error.Code);
        Assert.Equal(1, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task ATooLongReasonIsInvalid()
    {
        var check = Seed();
        var sending = await SendAsync(check.Id.Value, Guid.CreateVersion7(), Lemonade());
        var itemId = sending.Check.Rounds[0].Items[0].Id;

        await Assert.ThrowsAsync<ValidationException>(() => CancelAsync(itemId, new string('a', 501)));
        await Assert.ThrowsAsync<ValidationException>(() => CancelAsync(itemId, "a\0b"));

        Assert.Equal("Cancelled", (await CancelAsync(itemId, $"  {new string('a', 500)}  ")).Rounds[0].Items[0].Status);
    }

    [Fact]
    public async Task AnUnknownItemIsNotFound()
    {
        _world.SeedFloor();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => CancelAsync(Guid.CreateVersion7(), "error"));

        Assert.Equal("restaurant.check.not_found", error.Code);
    }

    [Fact]
    public async Task AWaiterCannotCancel()
    {
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Cancelling(
                RestaurantPermissions.TableRead, RestaurantPermissions.TableServe)
            .HandleAsync(new CancelCheckItemCommand(_world.TenantId, Guid.CreateVersion7(), "error"), Ct));

        Assert.Equal(0, _world.Floors.Reads + _world.Checks.Reads);
    }

    [Fact]
    public async Task ACancellationIsAuditedWithItsItem()
    {
        var check = Seed();
        var sending = await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger(1.5m));
        var itemId = sending.Check.Rounds[0].Items[0].Id;
        _world.Audit.Entries.Clear();

        await CancelAsync(itemId, "cliente cambió");

        var entry = Assert.Single(_world.Audit.Entries);
        Assert.Equal(
            ("restaurant.item.cancelled", "check_item", itemId.ToString()),
            (entry.Action, entry.ResourceType, entry.ResourceId));
        Assert.Equal([$"check:{check.Id.Value}", "item:HAM-1:1.5"], entry.ChangedFields);
    }

    /// <summary>La Limonada pasa a ser de «Gaseosas», hija de «Bebidas», que queda excluida de cocina.</summary>
    private (Guid Drinks, Guid Sodas, PosProductRef Lemonade, RestaurantSettings Settings) ExcludeDrinks()
    {
        var drinks = Guid.CreateVersion7();
        var sodas = Guid.CreateVersion7();
        _world.Categories.Categories.Add((_world.TenantId, new PosCategoryRef(drinks, "Bebidas", null, 0, null)));
        _world.Categories.Categories.Add((_world.TenantId, new PosCategoryRef(sodas, "Gaseosas", drinks, 0, null)));
        _world.Categories.Descendants[drinks] = [sodas];
        var lemonade = _lemonade with { CategoryId = sodas };
        _world.Products.Replace(lemonade);
        var settings = RestaurantSettings.CreateDefault(_world.TenantId);
        settings.Replace([drinks], RestaurantWorld.Now);
        _world.Settings.Stored.Add(settings);
        return (drinks, sodas, lemonade, settings);
    }

    private static IEnumerable<bool> SkippedBy(TableCheck check) =>
        check.Rounds.SelectMany(round => round.Items).Select(item => item.SkipsKitchen);

    [Fact]
    public async Task AnItemOfAnExcludedCategorySkipsTheKitchen()
    {
        var check = Seed();
        ExcludeDrinks();

        // La hamburguesa no tiene categoría: siempre va a cocina.
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger(), Lemonade());

        Assert.Equal([false, true], SkippedBy(check));
    }

    [Fact]
    public async Task ChangingTheSettingsDoesNotTouchWhatWasSent()
    {
        var check = Seed();
        var (_, _, _, settings) = ExcludeDrinks();
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Lemonade());

        settings.Replace([], RestaurantWorld.Now);
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Lemonade());

        Assert.Equal([true, false], SkippedBy(check));
    }

    [Fact]
    public async Task WithoutExclusionsTheCategoriesAreNotRead()
    {
        var check = Seed();

        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger(), Lemonade());

        Assert.Equal(0, _world.Categories.Expansions);
        Assert.Equal([false, false], SkippedBy(check));
    }

    [Fact]
    public async Task TheFloorShowsTheTotalOfEachCheck()
    {
        var check = Seed();
        var empty = _world.NewCheck(_world.Floors.Stored[0].Tables[1]);
        _world.Checks.Stored.Add(empty);
        await SendAsync(check.Id.Value, Guid.CreateVersion7(), Burger(), Lemonade());

        var floor = await new GetFloorHandler(
                _world.Floors, _world.Checks, _world.Context(RestaurantPermissions.TableRead), _world.TenantClock)
            .HandleAsync(new GetFloorQuery(_world.TenantId), Ct);

        Assert.Equal(
            [("COP", 43_000m), (null, 0m)],
            floor.Tables.Select(table => (table.Check!.Currency, table.Check.Total)));
    }
}
