using BuildingBlocks.Domain.Catalog;
using Modules.Catalog.Domain;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// La opción «maneja inventario» (spec 2026-12-15): nace prendida, un servicio nunca la tiene y el PUT sin el
/// valor la conserva.
/// </summary>
public sealed class ProductTracksInventoryTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly ProductPricing Pricing =
        new() { Prices = new Dictionary<string, decimal> { ["COP"] = 1000m } };

    private static Product NewProduct(ProductKind kind = ProductKind.Physical, bool tracksInventory = true) =>
        Product.Create(
            ProductId.New(),
            TenantId,
            "Vela de soja",
            new ProductDetails { Kind = kind },
            [],
            [new ProductVariantInput { Code = "VS-001", Pricing = Pricing }],
            [],
            Now,
            tracksInventory: tracksInventory);

    private static void Update(Product product, ProductKind kind, bool? tracksInventory) =>
        product.Update(
            "Vela de soja",
            new ProductDetails { Kind = kind },
            [],
            [new ProductVariantInput { Id = product.Variants.Single().Id.Value, Code = "VS-001", Pricing = Pricing }],
            [],
            Now.AddHours(1),
            tracksInventory: tracksInventory);

    [Fact]
    public void ANewProductTracksInventoryByDefault()
    {
        var product = Product.Create(
            ProductId.New(),
            TenantId,
            "Vela de soja",
            ProductDetails.Empty,
            new ProductVariantInput { Code = "VS-001", Pricing = Pricing },
            [],
            Now);

        Assert.True(product.TracksInventory);
    }

    [Fact]
    public void AProductCanBeCreatedWithoutTrackingInventory()
    {
        var product = NewProduct(tracksInventory: false);

        Assert.False(product.TracksInventory);
    }

    [Fact]
    public void AServiceNeverTracksInventory()
    {
        var product = NewProduct(ProductKind.Service, tracksInventory: true);

        Assert.False(product.TracksInventory);
    }

    [Fact]
    public void UpdateWithoutTheValueKeepsIt()
    {
        var product = NewProduct(tracksInventory: false);

        Update(product, ProductKind.Physical, tracksInventory: null);

        Assert.False(product.TracksInventory);
        Assert.Equal(2, product.Version);
    }

    [Fact]
    public void UpdateChangesItInTheSameVersionBump()
    {
        var product = NewProduct();

        Update(product, ProductKind.Physical, tracksInventory: false);

        Assert.False(product.TracksInventory);
        Assert.Equal(2, product.Version);
    }

    [Fact]
    public void TurningAProductIntoAServiceTurnsItOff()
    {
        var product = NewProduct();

        Update(product, ProductKind.Service, tracksInventory: true);

        Assert.False(product.TracksInventory);
    }

    [Fact]
    public void AServiceTurnedIntoAProductWithoutTheValueTracksInventory()
    {
        var product = NewProduct(ProductKind.Service);

        Update(product, ProductKind.Physical, tracksInventory: null);

        Assert.True(product.TracksInventory);
    }

    [Fact]
    public void AServiceTurnedIntoAProductKeepsAnExplicitFalse()
    {
        var product = NewProduct(ProductKind.Service);

        Update(product, ProductKind.Physical, tracksInventory: false);

        Assert.False(product.TracksInventory);
    }
}
