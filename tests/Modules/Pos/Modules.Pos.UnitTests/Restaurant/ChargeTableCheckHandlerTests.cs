using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using FluentValidation;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Domain;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 911, «Cobrar»: dos hamburguesas de 18.500 al 8 % y una limonada de 6.000 sin impuesto, 43.000 en total.</summary>
public sealed class ChargeTableCheckHandlerTests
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

    /// <summary>Una cuenta con esos platos ya entregados en la primera mesa libre.</summary>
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

    /// <summary>Una cuenta sin ninguna comanda.</summary>
    private TableCheck Empty()
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        return check;
    }

    private ChargeTableCheckCommand Command(
        TableCheck check, CashSession session, decimal? total = 43_000m, decimal? tip = 4_300m, Guid? id = null,
        PosPaymentRequest[]? payments = null, Guid? customerId = null) =>
        new(
            _world.TenantId, check.Id.Value, id ?? Guid.CreateVersion7(), session.Id.Value, total, tip,
            payments ?? [new("Card", (total ?? 0m) + (tip ?? 0m), null, null)], customerId);

    private ChargeTableCheckHandler Handler(params string[] permissions) =>
        new(_world.Checkout(permissions), _world.Checks, _world.Costs, _world.Audit, _world.Realtime, _world.Members,
            _world.Modules, _world.Context(permissions), new ChargeTableCheckValidator());

    private Task<PosSaleCreation> ChargeAsync(ChargeTableCheckCommand command, params string[] permissions) =>
        Handler(permissions.Length == 0 ? Seller : permissions).HandleAsync(command, Ct);

    [Fact]
    public async Task ChargingCreatesTheSaleAndClosesTheCheck()
    {
        var session = _world.OpenRegister();
        var check = Served();
        var command = Command(check, session);

        var creation = await ChargeAsync(command);

        Assert.True(creation.Created);
        var sale = creation.Sale;
        Assert.Equal((command.Id, "POS-000001", 43_000m, 4_300m), (sale.Id, sale.SaleNumber, sale.Total, sale.TipAmount));
        Assert.Equal(47_300m, Assert.Single(sale.Payments).Amount);
        Assert.Equal(
            [("Hamburguesa", 2m, 18_500m), ("Limonada", 1m, 6_000m)],
            sale.Lines.Select(line => (line.Name, line.Quantity, line.UnitPrice)));
        Assert.Equal(
            (TableCheckStatus.Charged, (MemberId?)new MemberId(_world.WaiterId)), (check.Status, check.ClosedBy));
        Assert.Equal((1, 1), (_world.UnitOfWork.SaveCalls, _world.UnitOfWork.Commits));
        Assert.Equal(
            [("pos.sale.created", "pos_sale"), ("restaurant.check.charged", "table_check")],
            _world.Audit.Entries.Select(entry => (entry.Action, entry.ResourceType)));
        var charged = _world.Audit.Entries[1];
        Assert.Equal(check.Id.Value.ToString(), charged.ResourceId);
        Assert.Equal([$"sale:{command.Id}", "tip:4300"], charged.ChangedFields);
        Assert.Equal(2, Assert.Single(_world.SaleEvents.Created).lines.Count);
        var notice = Assert.Single(_world.Realtime.Notices);
        Assert.Equal(("floor", (Guid?)check.Id.Value, 1, false), (notice.Topic, notice.CheckId, notice.Commits, notice.InTransaction));
    }

    // Sin catálogo: el precio es el que se fijó al enviar, aunque la regla vigente del tenant lo movería.
    [Fact]
    public async Task TheFixedPriceIsCharged()
    {
        var session = _world.OpenRegister("USD");
        var check = Seed([Item(_burger, "Hamburguesa", 1m, 10.55m, 0)], serve: true, "USD");
        _world.PriceRounding.Rule = new PriceRounding(0, PriceRoundingMode.Up);

        var creation = await ChargeAsync(Command(check, session, total: 10.55m, tip: 0m));

        Assert.Equal((10.55m, 10.55m), (Assert.Single(creation.Sale.Lines).UnitPrice, creation.Sale.Total));
    }

    [Fact]
    public async Task ACompanyWithoutVatChargesNoTax()
    {
        var session = _world.OpenRegister(chargesVat: false);
        var check = Served();

        var creation = await ChargeAsync(Command(check, session));

        Assert.Equal((0m, 43_000m), (creation.Sale.TaxAmount, creation.Sale.Total));
        Assert.All(creation.Sale.Lines, line => Assert.Equal(0, line.TaxPercentage));
    }

    // La sugerencia se calcula antes de que exista la venta: si las dos cuentas se separan, la propina sale de otra base.
    [Fact]
    public async Task TheSuggestedTipBaseIsTheSubtotalOfTheSale()
    {
        var session = _world.OpenRegister();
        var check = Served(Item(_burger, "Hamburguesa", 3, 18_333.33m, 8), Item(_lemonade, "Limonada", 1.5m, 6_111.11m, 19));

        var net = check.RemainingNetTotal(tax => tax);

        var creation = await ChargeAsync(Command(check, session, total: check.Total, tip: 0m));

        Assert.Equal(creation.Sale.Subtotal, net);
        Assert.NotEqual(creation.Sale.Total, creation.Sale.Subtotal);
    }

    [Fact]
    public async Task RepeatedVariantsAreSeparateLines()
    {
        var session = _world.OpenRegister();
        var check = Served(Item(_lemonade, "Limonada", 1m, 6_000m, 0), Item(_lemonade, "Limonada", 2m, 6_000m, 0));

        var creation = await ChargeAsync(Command(check, session, total: 18_000m, tip: 0m));

        Assert.Equal([1m, 2m], creation.Sale.Lines.Select(line => line.Quantity));
        Assert.Equal(2, Assert.Single(_world.SaleEvents.Created).lines.Count);
    }

    [Fact]
    public async Task CancelledItemsAreNotCharged()
    {
        var session = _world.OpenRegister();
        var check = Served();
        check.CancelItem(check.ActiveItems()[1].Id, "se cayó", new MemberId(_world.WaiterId), RestaurantWorld.Now);

        var creation = await ChargeAsync(Command(check, session, total: 37_000m, tip: 0m));

        Assert.Equal("Hamburguesa", Assert.Single(creation.Sale.Lines).Name);
    }

    [Fact]
    public async Task ARepeatAnswersTheSameSale()
    {
        var session = _world.OpenRegister();
        var check = Served();
        var command = Command(check, session);
        var first = await ChargeAsync(command);
        session.Close(100_000m, null, RestaurantWorld.Now);

        var repeat = await ChargeAsync(command);

        Assert.False(repeat.Created);
        Assert.Equal(first.Sale.Id, repeat.Sale.Id);
        Assert.Single(_world.Sales.Stored);
        Assert.Single(_world.SaleEvents.Created);
        Assert.Single(_world.Realtime.Notices);
        Assert.Equal(2, _world.Audit.Entries.Count);
    }

    [Theory]
    [InlineData("tip")]
    [InlineData("payments")]
    [InlineData("check")]
    [InlineData("customer")]
    [InlineData("total")]
    public async Task TheSameIdWithOtherContentConflicts(string changed)
    {
        var session = _world.OpenRegister();
        var check = Served();
        var command = Command(check, session);
        await ChargeAsync(command);
        var other = changed switch
        {
            "tip" => command with { TipAmount = 4_000m },
            "payments" => command with { Payments = [new("Transfer", 47_300m, null, null)] },
            "check" => command with { CheckId = Guid.CreateVersion7() },
            "customer" => command with { CustomerId = Guid.CreateVersion7() },
            _ => command with { ExpectedTotal = 42_000m },
        };

        var error = await Assert.ThrowsAsync<PosDomainException>(() => ChargeAsync(other));

        Assert.Equal("pos.sale.id_conflict", error.Code);
        Assert.Single(_world.Sales.Stored);
    }

    [Fact]
    public async Task TheIdOfACounterSaleConflicts()
    {
        var session = _world.OpenRegister();
        var check = Served();
        var command = Command(check, session);
        var item = Guid.CreateVersion7();
        var counter = PosSale.Create(
            new PosSaleId(command.Id), PosFixtures.Fingerprint, session,
            [new PosSaleLineInput(item, item, "KIT-1", "Kit", 1m, 1_000m, 0m, 0)], [PosFixtures.Cash(1_000m)],
            RestaurantWorld.Now);
        _world.Sales.Stored.Add(counter);

        var error = await Assert.ThrowsAsync<PosDomainException>(() => ChargeAsync(command));

        Assert.Equal("pos.sale.id_conflict", error.Code);
        Assert.Equal(TableCheckStatus.Open, check.Status);
    }

    [Theory]
    [InlineData("no register", "pos.session.not_open")]
    [InlineData("other register", "pos.sale.session_mismatch")]
    [InlineData("pending items", "restaurant.check.pending_items")]
    [InlineData("other currency", "restaurant.check.currency_mismatch")]
    [InlineData("total changed", "restaurant.check.total_changed")]
    [InlineData("invalid tip", "restaurant.tip.invalid")]
    [InlineData("insufficient payment", "pos.sale.payment_insufficient")]
    [InlineData("no items", "pos.sale.lines_required")]
    public async Task ARejectedChargeChangesNothing(string reason, string code)
    {
        var session = _world.OpenRegister(reason == "other currency" ? "USD" : "COP");
        var check = reason switch
        {
            "pending items" => Seed(Lunch(), serve: false),
            "no items" => Empty(),
            _ => Served(),
        };
        var command = reason switch
        {
            "other register" => Command(check, session) with { CashSessionId = Guid.CreateVersion7() },
            "total changed" => Command(check, session, total: 40_000m),
            "invalid tip" => Command(check, session, tip: -1m),
            "insufficient payment" => Command(check, session, payments: [new("Card", 43_000m, null, null)]),
            "no items" => Command(check, session, total: 0m, tip: 0m, payments: [new("Cash", null, 0m, null)]),
            _ => Command(check, session),
        };
        if (reason == "no register")
        {
            session.Close(100_000m, null, RestaurantWorld.Now);
        }

        var error = await Assert.ThrowsAnyAsync<BuildingBlocks.Domain.DomainException>(() => ChargeAsync(command));

        Assert.Equal(code, error.Code);
        Assert.Empty(_world.Sales.Stored);
        Assert.Equal(0, _world.Numbers.Calls);
        Assert.Empty(_world.SaleEvents.Created);
        Assert.Empty(_world.Realtime.Notices);
        Assert.Equal(TableCheckStatus.Open, check.Status);
    }

    [Fact]
    public async Task AnUnknownCheckIsNotFound()
    {
        var session = _world.OpenRegister();
        var check = Served();

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => ChargeAsync(Command(check, session) with { CheckId = Guid.CreateVersion7() }));

        Assert.Equal("restaurant.check.not_found", error.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LosingTheSaveIsAConflictOrARepeat(bool sameChargeWon)
    {
        var session = _world.OpenRegister();
        var check = Served();
        var command = Command(check, session);
        _world.UnitOfWork.OnSave.Enqueue(() =>
        {
            if (sameChargeWon)
            {
                var item = Guid.CreateVersion7();
                var winner = PosSale.Create(
                    new PosSaleId(command.Id), PosSaleFingerprint.ComputeCharge(command), session,
                    [new PosSaleLineInput(item, item, "KIT-1", "Kit", 1m, 1_000m, 0m, 0)], [PosFixtures.Cash(1_000m)],
                    RestaurantWorld.Now);
                winner.AssignNumber(7);
                _world.Sales.Stored.Add(winner);
            }

            return new RequestConcurrencyException("concurrency.conflict", "The cash session changed.");
        });

        if (sameChargeWon)
        {
            var creation = await ChargeAsync(command);
            Assert.False(creation.Created);
            Assert.Equal("POS-000007", creation.Sale.SaleNumber);
        }
        else
        {
            await Assert.ThrowsAsync<RequestConcurrencyException>(() => ChargeAsync(command));
            Assert.Empty(_world.Sales.Stored);
        }

        Assert.Equal(1, _world.UnitOfWork.ResetCalls);
        Assert.Empty(_world.Realtime.Notices);
    }

    [Fact]
    public async Task WithRestaurantOffItIsForbidden()
    {
        var session = _world.OpenRegister();
        var check = Served();
        _world.Modules.Stored = TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Restaurant).ToArray();
        _world.Calls.Clear();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => ChargeAsync(Command(check, session)));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
        Assert.Equal(0, _world.Checks.Reads);
        Assert.Empty(_world.Calls);
    }

    [Fact]
    public async Task WithoutSaleCreateItIsForbidden()
    {
        var session = _world.OpenRegister();
        var check = Served();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ChargeAsync(Command(check, session), RestaurantPermissions.TableServe));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(0, _world.Checks.Reads);
        Assert.Empty(_world.Calls);
    }

    [Fact]
    public async Task AZeroTotalNeedsTheDiscountPermission()
    {
        var session = _world.OpenRegister();
        var check = Served(Item(_lemonade, "Cortesía", 1m, 0m, 0));
        var command = Command(check, session, total: 0m, tip: 0m, payments: [new("Cash", null, 0m, null)]);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => ChargeAsync(command));

        Assert.Equal("pos.sale.discount_not_allowed", error.Code);
        var creation = await ChargeAsync(command, PosPermissions.SaleCreate, PosPermissions.SaleDiscount);
        Assert.True(creation.Created);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(43_000, null)]
    public async Task AMissingTotalOrTipIsNotZero(int? total, int? tip)
    {
        var session = _world.OpenRegister();
        var check = Served();

        var error = await Assert.ThrowsAsync<ValidationException>(
            () => ChargeAsync(Command(check, session, total: total, tip: tip, payments: [new("Card", 43_000m, null, null)])));

        Assert.Equal(
            total is null ? nameof(ChargeTableCheckCommand.ExpectedTotal) : nameof(ChargeTableCheckCommand.TipAmount),
            Assert.Single(error.Errors).PropertyName);
    }
}
