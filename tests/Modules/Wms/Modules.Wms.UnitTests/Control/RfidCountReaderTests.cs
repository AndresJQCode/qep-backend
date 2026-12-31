using BuildingBlocks.Domain.Catalog;
using FluentValidation;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Control;

/// <summary>La lectura que comparten el preview y el envío de un conteo por RFID.</summary>
public sealed class RfidCountReaderTests
{
    private readonly RfidCountWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<RfidCountReading> ReadAsync(
        IReadOnlyList<string> epcs,
        IReadOnlyList<RfidCountQuantity>? quantities = null,
        RfidCountVariants? variants = null,
        IReadOnlyList<Guid>? placed = null) =>
        _world.Reader().ReadAsync(
            RfidCountWorld.Tenant, [_world.Bin], epcs, quantities ?? [], placed ?? [], variants ?? new RfidCountVariants(), Ct);

    [Fact]
    public async Task ARepeatedTagCountsOnce()
    {
        var food = _world.Variant("Cuido");
        _world.Tag("AAAA", food);
        _world.Stock(food, 1m);

        var reading = await ReadAsync(["aaaa", "AAAA"]);

        Assert.Equal(1, Assert.Single(reading.Products).Result.TagsRead);
        Assert.Equal(0, reading.UnknownTags);
    }

    [Fact]
    public async Task UnregisteredTagsAndTagsOfADeletedVariantAreUnknown()
    {
        _world.Tag("BBBB", Guid.CreateVersion7());

        var reading = await ReadAsync(["AAAA", "BBBB"]);

        Assert.Equal(2, reading.UnknownTags);
        Assert.Empty(reading.Products);
    }

    [Fact]
    public async Task TheProductsAreTheOnesStockedReadOrTyped()
    {
        var typed = _world.Variant("abono");
        var read = _world.Variant("Cuido", "20 kg");
        var stocked = _world.Variant("Arena");
        _world.Tag("AAAA", read);
        _world.Stock(stocked, 3m);
        _world.Stock(read, 1m);

        var reading = await ReadAsync(["AAAA"], [new RfidCountQuantity(typed, 2m)]);

        Assert.Equal([typed, stocked, read], reading.Products.Select(product => product.Variant.VariantId));
        Assert.Equal(
            [RfidCountStatus.Unexpected, RfidCountStatus.Untagged, RfidCountStatus.Matches],
            reading.Products.Select(product => product.Result.Status));
    }

    [Fact]
    public async Task ASerialProductAndItsTaggedStateComeFromItsProfileAndItsTags()
    {
        var serial = _world.Variant("Equipo");
        _world.Stock(serial, 2m);
        _world.Profiles.Add(RfidCountWorldProfiles.Serial(serial));
        var tagged = _world.Variant("Harina");
        _world.Tag("CCCC", tagged);
        _world.Stock(tagged, 4m);

        var reading = await ReadAsync([]);

        Assert.Equal(
            [RfidCountStatus.SerialTracked, RfidCountStatus.Differs],
            reading.Products.Select(product => product.Result.Status));
    }

    [Fact]
    public async Task AnUnknownTypedVariantNamesItsPosition()
    {
        var food = _world.Variant("Cuido");

        var error = await Assert.ThrowsAsync<ValidationException>(() => ReadAsync(
            [], [new RfidCountQuantity(food, 1m), new RfidCountQuantity(Guid.CreateVersion7(), 1m)]));

        Assert.Equal("quantities[1].variantId", Assert.Single(error.Errors).PropertyName);
    }

    [Fact]
    public async Task TooManyDecimalsForTheUnitNameTheirPosition()
    {
        var bag = _world.Variant("Bulto");
        var grain = _world.Variant("Grano", unit: SalesUnit.Kilogram);

        var error = await Assert.ThrowsAsync<ValidationException>(() => ReadAsync(
            [], [new RfidCountQuantity(bag, 1.5m), new RfidCountQuantity(grain, 1.25m)]));

        Assert.Equal("quantities[0].quantity", Assert.Single(error.Errors).PropertyName);
    }

    [Fact]
    public async Task ASecondReadAsksTheCatalogOnlyForNewVariants()
    {
        var first = _world.Variant("Cuido");
        var second = _world.Variant("Arena");
        _world.Stock(first, 1m);
        var variants = new RfidCountVariants();
        await ReadAsync([], variants: variants);
        _world.Stock(second, 1m);
        _world.CatalogRequests.Clear();

        var reading = await ReadAsync([], variants: variants);

        Assert.Equal([second], Assert.Single(_world.CatalogRequests));
        Assert.Equal([second, first], reading.Products.Select(product => product.Variant.VariantId));
    }

    [Fact]
    public async Task AnUnknownPlacedVariantNamesItsPosition()
    {
        var food = _world.Variant("Cuido");

        var error = await Assert.ThrowsAsync<ValidationException>(
            () => ReadAsync([], placed: [food, Guid.CreateVersion7()]));
        Assert.Equal("placements[1].variantId", Assert.Single(error.Errors).PropertyName);

        var both = await Assert.ThrowsAsync<ValidationException>(() => ReadAsync(
            [], [new RfidCountQuantity(Guid.CreateVersion7(), 1m)], placed: [Guid.CreateVersion7()]));
        Assert.Equal(
            ["quantities[0].variantId", "placements[0].variantId"], both.Errors.Select(failure => failure.PropertyName));
    }

    [Fact]
    public async Task APlacedVariantThatWasNotReadIsNotAProduct()
    {
        var food = _world.Variant("Cuido");

        var reading = await ReadAsync([], placed: [food]);

        Assert.Empty(reading.Products);
    }

    [Fact]
    public async Task AProductSaysWhetherItIsLotTracked()
    {
        var lot = _world.Variant("Cuido");
        var plain = _world.Variant("Arena");
        _world.Stock(lot, 1m);
        _world.Stock(plain, 1m);
        _world.Profiles.Add(VariantLogisticsProfile.Create(
            RfidCountWorld.Tenant,
            lot,
            lot,
            new ProfileChanges(
                UomCode.Parse("UND"), 0, TrackingPolicy.Lot, false, null, null, null, null, null, null, null, []),
            RfidCountWorld.Now));

        var reading = await ReadAsync([]);

        Assert.Equal(
            [(plain, false), (lot, true)],
            reading.Products.Select(product => (product.Variant.VariantId, product.IsLotTracked)));
        Assert.Equal(1m, reading.Products[0].Balances.Sum(balance => balance.OnHand));
    }
}
