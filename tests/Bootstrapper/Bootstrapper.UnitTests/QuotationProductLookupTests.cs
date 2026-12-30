using BuildingBlocks.Domain.Catalog;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-10-20 §3.4 y §4: los adaptadores de Catalog hacia Quotations hablan de **variantes**. La línea pinta el nombre
/// visible, el código, la foto y las escalas de la variante que vende; el precio, las escalas y los empaques salen de la
/// variante y la tasa, del producto.
/// </summary>
public sealed class QuotationProductLookupTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task QuotationLookupReturnsVariantNameImageAndScales()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png"));
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), images);

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value], Ct);

        var medium = Assert.Single(found).Value;
        Assert.Equal(world.Medium.Id.Value, medium.VariantId);
        Assert.Equal(world.Product.Id.Value, medium.ProductId);
        Assert.Equal("Camiseta básica – M", medium.Name);
        Assert.Equal("CAM-M", medium.Code);
        Assert.Equal("https://cdn.example.co/m.png", medium.ImageUrl);
        var scale = Assert.Single(medium.Scales);
        Assert.Equal(QuotationPriceScaleRestriction.PackagingUnit, scale.Restriction);
        Assert.Equal(10m, scale.Discount);
        Assert.Equal([12], scale.PackagingUnits);
    }

    // L no eligió foto: muestra la principal del producto. Las dos variantes del lote piden sus fotos en una sola llamada.
    [Fact]
    public async Task QuotationLookupFallsBackToProductMainImage()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png"));
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), images);

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value, world.Large.Id.Value], Ct);

        Assert.Equal("https://cdn.example.co/main.png", found[world.Large.Id.Value].ImageUrl);
        Assert.Equal("https://cdn.example.co/m.png", found[world.Medium.Id.Value].ImageUrl);
        Assert.Equal("Camiseta básica – L", found[world.Large.Id.Value].Name);
        Assert.Empty(found[world.Large.Id.Value].Scales);
        Assert.Equal(1, images.Calls);
    }

    // Una foto propia que no está disponible no cae a la principal: el formulario del producto muestra lo mismo.
    [Fact]
    public async Task QuotationLookupOwnImageNotAvailableGivesNoUrl()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png"),
            new ProductImageRef(world.MediumFileId, TenantId, "image/png", false, "https://cdn.example.co/m.png"));
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), images);

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value], Ct);

        Assert.Null(found[world.Medium.Id.Value].ImageUrl);
    }

    // Spec 2026-12-03 miniaturas-producto: la miniatura es del mismo archivo que la imagen (propia o, sin ella, la principal).
    [Fact]
    public async Task QuotationLookupReturnsTheThumbnailOfTheSameFileAsTheImage()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png", "https://cdn.example.co/main-t.webp"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png", "https://cdn.example.co/m-t.webp"));
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), images);

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value, world.Large.Id.Value], Ct);

        Assert.Equal("https://cdn.example.co/m-t.webp", found[world.Medium.Id.Value].ThumbnailUrl);
        Assert.Equal("https://cdn.example.co/main-t.webp", found[world.Large.Id.Value].ThumbnailUrl);
        Assert.Equal(1, images.Calls);
    }

    // D-4: una foto propia sin miniatura no cae a la miniatura de la principal: pintaría otra foto.
    [Fact]
    public async Task AnOwnPhotoWithoutThumbnailDoesNotFallBackToTheMainThumbnail()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png", "https://cdn.example.co/main-t.webp"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png", thumbnailUrl: null));
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), images);

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value], Ct);

        Assert.Equal("https://cdn.example.co/m.png", found[world.Medium.Id.Value].ImageUrl);
        Assert.Null(found[world.Medium.Id.Value].ThumbnailUrl);
    }

    // Una línea vieja sigue necesitando el nombre de lo que vendió aunque el producto se haya dado de baja después.
    [Fact]
    public async Task QuotationLookupIncludesInactiveProducts()
    {
        var world = VariantWorld.Create(TenantId, Now);
        world.Product.Deactivate(Now);
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeProductImageLookup());

        var found = await lookup.FindManyAsync(TenantId, [world.Large.Id.Value], Ct);

        Assert.Equal("Camiseta básica – L", found[world.Large.Id.Value].Name);
    }

    // La variante por defecto se llama como el producto; sin opciones no hay nada que leer de la biblioteca.
    [Fact]
    public async Task QuotationLookupDefaultVariantUsesTheProductNameWithoutReadingOptions()
    {
        var product = SimpleProduct("SH-400");
        var options = new FakeOptionDefinitionRepository();
        var lookup = new QuotationProductLookup(new FakeProductRepository(product), options, new FakeProductImageLookup());

        var found = await lookup.FindManyAsync(TenantId, [product.Id.Value], Ct);

        Assert.Equal("Shampoo 400 ml", found[product.Id.Value].Name);
        Assert.Equal("SH-400", found[product.Id.Value].Code);
        Assert.Equal(0, options.Calls);
    }

    [Fact]
    public async Task QuotationLookupIgnoresVariantsOfAnotherTenant()
    {
        var world = VariantWorld.Create(Guid.CreateVersion7(), Now);
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeProductImageLookup());

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value], Ct);

        Assert.Empty(found);
    }

    [Fact]
    public async Task PricingLookupReturnsVariantPricesAndProductTax()
    {
        var rate = TaxRate.Create(TaxRateId.New(), TenantId, "IVA 19", 19, "IVA", "CO", null, null, Now);
        var world = VariantWorld.Create(TenantId, Now, taxRateId: rate.Id);
        var lookup = new QuotationProductPricingLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeTaxRateRepository(rate), new FakePriceListPricing());

        var large = await lookup.FindVariantAsync(TenantId, world.Large.Id.Value, Ct);

        Assert.NotNull(large);
        Assert.Equal(world.Large.Id.Value, large.VariantId);
        Assert.Equal(world.Product.Id.Value, large.ProductId);
        Assert.Equal(TenantId, large.TenantId);
        Assert.Equal("Camiseta básica – L", large.Name);
        Assert.Equal("CAM-L", large.Code);
        Assert.True(large.IsActive);
        Assert.Equal(new Dictionary<string, decimal> { ["COP"] = 32_000m }, large.Prices);
        Assert.Empty(large.Scales);
        Assert.Equal(19, large.TaxPercentage);
    }

    // Spec 2026-11-22 (D-5): la cotización y el pedido manual se precian con la lista de Quotations; la tienda y sus pedidos, con la
    // de Store. El método sin canal es el de cotizaciones.
    [Fact]
    public async Task PricingLookupUsesTheQuotationsListByDefault()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var pricing = new FakePriceListPricing(PriceChannel.Quotations, factor: 2m);
        var lookup = new QuotationProductPricingLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeTaxRateRepository(), pricing);

        var large = await lookup.FindVariantAsync(TenantId, world.Large.Id.Value, Ct);

        Assert.Equal(64_000m, large!.Prices["COP"]);
        Assert.Equal([PriceChannel.Quotations], pricing.RequestedChannels);
    }

    [Fact]
    public async Task PricingLookupUsesTheStoreListForTheStoreChannel()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var pricing = new FakePriceListPricing(PriceChannel.Store, factor: 1.5m);
        var lookup = new QuotationProductPricingLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeTaxRateRepository(), pricing);

        var found = await lookup.FindManyAsync(TenantId, [world.Large.Id.Value], QuotationPriceChannel.Store, Ct);

        Assert.Equal(48_000m, found[world.Large.Id.Value].Prices["COP"]);
        Assert.Equal([PriceChannel.Store], pricing.RequestedChannels);
    }

    // Cada variante con sus escalas y sus empaques: los de M no se le prestan a L.
    [Fact]
    public async Task PricingLookupFindManyKeepsEachVariantScales()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var lookup = new QuotationProductPricingLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeTaxRateRepository(), new FakePriceListPricing());

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value, world.Large.Id.Value], Ct);

        Assert.Equal([12], Assert.Single(found[world.Medium.Id.Value].Scales).PackagingUnits);
        Assert.Empty(found[world.Large.Id.Value].Scales);
        Assert.Equal(30_000m, found[world.Medium.Id.Value].Prices["COP"]);
        Assert.Null(found[world.Medium.Id.Value].TaxPercentage);
    }

    // La variante de un producto dado de baja no se vende, pero se devuelve: revalorizar una línea ya cotizada no se bloquea.
    [Fact]
    public async Task PricingLookupVariantOfInactiveProductIsNotSellable()
    {
        var world = VariantWorld.Create(TenantId, Now);
        world.Product.Deactivate(Now);
        var lookup = new QuotationProductPricingLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeTaxRateRepository(), new FakePriceListPricing());

        var medium = await lookup.FindVariantAsync(TenantId, world.Medium.Id.Value, Ct);

        Assert.NotNull(medium);
        Assert.False(medium.IsActive);
    }

    [Fact]
    public async Task PricingLookupUnknownVariantIsNull()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var lookup = new QuotationProductPricingLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeTaxRateRepository(), new FakePriceListPricing());

        Assert.Null(await lookup.FindVariantAsync(TenantId, Guid.CreateVersion7(), Ct));
        Assert.Null(await lookup.FindVariantAsync(Guid.CreateVersion7(), world.Medium.Id.Value, Ct));
    }

    // Spec 2026-11-18 §3.4: la línea fija tipo y unidad al nacer, y los dos puertos los traen del producto.
    [Fact]
    public async Task PricingLookupCarriesTheProductKindAndSalesUnit()
    {
        var service = SimpleProduct("SOP-1", new ProductDetails { Kind = ProductKind.Service, SalesUnit = SalesUnit.Hour });
        var lookup = new QuotationProductPricingLookup(
            new FakeProductRepository(service), new FakeOptionDefinitionRepository(), new FakeTaxRateRepository(), new FakePriceListPricing());

        var found = await lookup.FindVariantAsync(TenantId, service.Id.Value, Ct);

        Assert.NotNull(found);
        Assert.Equal((ProductKind.Service, SalesUnit.Hour), (found.Kind, found.SalesUnit));
    }

    [Fact]
    public async Task QuotationLookupCarriesTheProductKindAndSalesUnit()
    {
        var service = SimpleProduct("SOP-1", new ProductDetails { Kind = ProductKind.Service, SalesUnit = SalesUnit.Hour });
        var physical = SimpleProduct("SH-400");
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(service, physical), new FakeOptionDefinitionRepository(), new FakeProductImageLookup());

        var found = await lookup.FindManyAsync(TenantId, [service.Id.Value, physical.Id.Value], Ct);

        Assert.Equal((ProductKind.Service, SalesUnit.Hour), (found[service.Id.Value].Kind, found[service.Id.Value].SalesUnit));
        Assert.Equal((ProductKind.Physical, SalesUnit.Unit), (found[physical.Id.Value].Kind, found[physical.Id.Value].SalesUnit));
    }

    // Tarjeta 939: el detalle del pedido mayorista sólo muestra el disponible de lo que maneja inventario.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuotationLookupSaysWhetherTheProductTracksInventory(bool tracks)
    {
        var world = VariantWorld.Create(TenantId, Now, tracksInventory: tracks);
        var lookup = new QuotationProductLookup(
            new FakeProductRepository(world.Product), new FakeOptionDefinitionRepository(world.Size), new FakeProductImageLookup());

        var found = await lookup.FindManyAsync(TenantId, [world.Medium.Id.Value], Ct);

        Assert.Equal(tracks, found[world.Medium.Id.Value].TracksInventory);
    }

    private static ProductImageRef Available(Guid fileId, string url, string? thumbnailUrl = null) =>
        new(fileId, TenantId, "image/png", true, url, thumbnailUrl);

    private static Product SimpleProduct(string code, ProductDetails? details = null) =>
        Product.Create(
            ProductId.New(), TenantId, "Shampoo 400 ml",
            details ?? ProductDetails.Empty,
            new ProductVariantInput { Code = code, Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = 11_900m } } },
            [],
            Now);
}
