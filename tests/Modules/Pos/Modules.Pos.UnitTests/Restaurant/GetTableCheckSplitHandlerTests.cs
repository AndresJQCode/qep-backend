using BuildingBlocks.Application;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Domain;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 913, «Partes iguales»: el servidor divide lo que falta y la propina sugerida.</summary>
public sealed class GetTableCheckSplitHandlerTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CheckItemInput Item(string name, decimal quantity, decimal price, int tax) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", name, quantity, price, tax, null);

    /// <summary>Una cuenta con esos platos ya entregados; sin platos, sin ninguna comanda.</summary>
    private TableCheck Seed(params CheckItemInput[] items)
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        if (items.Length == 0)
        {
            return check;
        }

        var waiter = new MemberId(_world.WaiterId);
        var round = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), items, "COP", TableCheck.FixedPrices, waiter, "Laura Gómez",
            RestaurantWorld.Now);
        foreach (var item in round.Items)
        {
            check.MarkItemServed(item.Id, waiter, RestaurantWorld.Now);
        }

        return check;
    }

    // Dos hamburguesas de 18.500 al 8 % y un agua de 6.000 sin impuesto: 43.000.
    private TableCheck Lunch() => Seed(Item("Hamburguesa", 2m, 18_500m, 8), Item("Agua", 1m, 6_000m, 0));

    private Task<TableCheckSplitDto> SplitAsync(Guid checkId, int? parts, params string[] permissions)
    {
        var granted = permissions.Length == 0 ? [PosPermissions.SaleCreate] : permissions;
        return new GetTableCheckSplitHandler(_world.Checks, _world.Modules, _world.Context(granted), _world.Details(granted))
            .HandleAsync(new GetTableCheckSplitQuery(_world.TenantId, checkId, parts), Ct);
    }

    [Fact]
    public async Task ThePartsAddUpToWhatIsLeft()
    {
        _world.PriceRounding.Rule = new(0, BuildingBlocks.Domain.Pricing.PriceRoundingMode.Nearest);
        var check = Lunch();

        var split = await SplitAsync(check.Id.Value, 3);

        Assert.Equal((check.Id.Value, "COP", 43_000m, 4_025m), (split.CheckId, split.Currency, split.Total, split.SuggestedTipAmount));
        Assert.Equal(
            [(14_334m, 1_342m), (14_333m, 1_342m), (14_333m, 1_341m)],
            split.Parts.Select(part => (part.Amount, part.SuggestedTipAmount)));

        var burger = check.ActiveItems()[0];
        check.Charge(
            check.SelectForCharge([new CheckItemSelection(burger.Id, 1m)], "COP", 18_500m),
            new MemberId(_world.WaiterId), RestaurantWorld.Now);
        var rest = await SplitAsync(check.Id.Value, 3);

        Assert.Equal(24_500m, rest.Total);
        Assert.Equal([8_167m, 8_167m, 8_166m], rest.Parts.Select(part => part.Amount));
    }

    // E9.
    [Fact]
    public async Task NinetyThousandInThreeIsThirtyEach()
    {
        var check = Seed(Item("Parrillada", 1m, 90_000m, 8));

        var split = await SplitAsync(check.Id.Value, 3);

        Assert.Equal([30_000m, 30_000m, 30_000m], split.Parts.Select(part => part.Amount));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(100, false)]
    [InlineData(2, true)]
    public async Task InvalidPartsMarkTheField(int? parts, bool empty)
    {
        var check = empty ? Seed() : Lunch();

        var error = await Assert.ThrowsAsync<SplitException>(() => SplitAsync(check.Id.Value, parts));

        Assert.Equal("restaurant.split.parts_invalid", error.Code);
        Assert.Equal(["parts"], error.FieldErrors.Keys);
    }

    [Fact]
    public async Task APartCannotBeZero()
    {
        _world.PriceRounding.Rule = new(0, BuildingBlocks.Domain.Pricing.PriceRoundingMode.Nearest);
        var check = Seed(Item("Chicle", 1m, 2m, 0));

        var error = await Assert.ThrowsAsync<SplitException>(() => SplitAsync(check.Id.Value, 3));

        Assert.Equal("restaurant.split.parts_invalid", error.Code);
    }

    [Fact]
    public async Task AClosedCheckCannotBeSplit()
    {
        var check = Lunch();
        check.Charge(check.SelectForCharge(null, "COP", 43_000m), new MemberId(_world.WaiterId), RestaurantWorld.Now);

        var error = await Assert.ThrowsAsync<PosDomainException>(() => SplitAsync(check.Id.Value, 3));

        Assert.Equal("restaurant.check.closed", error.Code);
    }

    [Fact]
    public async Task AnUnknownCheckIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => SplitAsync(Guid.CreateVersion7(), 3));

        Assert.Equal("restaurant.check.not_found", error.Code);
    }

    [Fact]
    public async Task WithRestaurantOffItIsForbidden()
    {
        var check = Lunch();
        _world.Modules.Stored = TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Restaurant).ToArray();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => SplitAsync(check.Id.Value, 3));

        Assert.Equal("tenancy.module_not_enabled", error.Code);
        Assert.Equal(0, _world.Checks.Reads);
    }

    [Fact]
    public async Task WithoutSaleCreateItIsForbidden()
    {
        var check = Lunch();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => SplitAsync(check.Id.Value, 3, RestaurantPermissions.TableServe));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(0, _world.Checks.Reads);
    }
}
