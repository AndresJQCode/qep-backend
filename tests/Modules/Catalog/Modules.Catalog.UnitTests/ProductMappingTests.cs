using Modules.Catalog.Application;
using Modules.Catalog.Domain;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// The wire order of a product's price scales.
///
/// The aggregate keeps the scales in the order they were written, and EF materializes them in
/// whatever order the database returns, so neither is a contract the screen can rely on. The
/// grid paints the scales from the smallest tier up, and it should not have to sort them: the
/// Excel export already orders by <c>FromUnit</c> (<c>ClosedXmlProductExportBuilder</c>), and
/// every product response goes through this mapping.
/// </summary>
public sealed class ProductMappingTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 9, 20, 12, 0, 0, TimeSpan.Zero);

    private static PriceScaleInput Scale(int fromUnit, int toUnit) =>
        new(fromUnit, toUnit, 0m, PriceScaleRestriction.Multiple, 1, false);

    [Fact]
    public void OrdersPriceScalesByFromUnit()
    {
        var product = Product.Create(
            ProductId.New(),
            TenantId,
            "Vela de soja",
            ProductDetails.Empty,
            new ProductVariantInput
            {
                Code = "VS-001",
                Pricing = new ProductPricing
                {
                    Prices = new Dictionary<string, decimal> { ["COP"] = 400_000m, ["USD"] = 100m },
                    Scales = [Scale(20, 29), Scale(1, 9), Scale(10, 19)]
                }
            }, [],
            Now);

        var dto = product.ToDto(ProductReadLookups.Empty(TenantId));

        Assert.Equal([1, 10, 20], Assert.Single(dto.Variants).PriceScales.Select(scale => scale.FromUnit));
    }

    // Spec D10: prices and finals travel in catalogue order (COP, USD, EUR), not insertion order,
    // and the finals are derived for each currency the product has (spec D4).
    [Fact]
    public void PricesAndDerivedFinalsComeInCatalogueOrder()
    {
        var product = Product.Create(
            ProductId.New(), Guid.CreateVersion7(), "Vela de soja", ProductDetails.Empty, new ProductVariantInput
            {
                Code = "VS-001",
                Pricing = new ProductPricing
                {
                    Prices = new Dictionary<string, decimal> { ["EUR"] = 11.4m, ["COP"] = 45_000m },
                    Scales = [new PriceScaleInput(1, 9, 10m, PriceScaleRestriction.Multiple, 1)]
                }
            }, [],
            DateTimeOffset.UtcNow);

        var variant = Assert.Single(product.ToDto(ProductReadLookups.Empty(TenantId)).Variants);

        Assert.Equal(["COP", "EUR"], variant.Prices.Keys);
        var scale = Assert.Single(variant.PriceScales);
        Assert.Equal(new Dictionary<string, decimal> { ["COP"] = 40_500m, ["EUR"] = 10.26m }, scale.Finals);
        Assert.Equal(["COP", "EUR"], scale.Finals.Keys);
    }

    // The finals follow the base prices of the product they are read from: the same discount on
    // a product that only has COP yields a COP final and nothing else.
    [Fact]
    public void FinalsFollowTheBasePricesOfTheProductTheScaleBelongsTo()
    {
        PriceScaleInput scale = new(1, 9, 10m, PriceScaleRestriction.Multiple, 1);
        var both = Product.Create(
            ProductId.New(), TenantId, "Vela", ProductDetails.Empty, new ProductVariantInput
            {
                Code = "VS-BOTH",
                Pricing = new ProductPricing
                {
                    Prices = new Dictionary<string, decimal> { ["COP"] = 45_000m, ["USD"] = 12.5m },
                    Scales = [scale]
                }
            }, [],
            Now);
        var copOnly = Product.Create(
            ProductId.New(), TenantId, "Vela", ProductDetails.Empty, new ProductVariantInput
            {
                Code = "VS-COP",
                Pricing = new ProductPricing
                {
                    Prices = new Dictionary<string, decimal> { ["COP"] = 20_000m },
                    Scales = [scale]
                }
            }, [],
            Now);

        Assert.Equal(
            new Dictionary<string, decimal> { ["COP"] = 40_500m, ["USD"] = 11.25m },
            Assert.Single(Assert.Single(both.ToDto(ProductReadLookups.Empty(TenantId)).Variants).PriceScales).Finals);
        Assert.Equal(
            new Dictionary<string, decimal> { ["COP"] = 18_000m },
            Assert.Single(Assert.Single(copOnly.ToDto(ProductReadLookups.Empty(TenantId)).Variants).PriceScales).Finals);
    }

    private static SellableVariantSummary Sellable(
        Guid? galleryFileId = null,
        IReadOnlyList<Guid>? valueIds = null) =>
        new(
            new ProductId(Guid.CreateVersion7()),
            new VariantId(Guid.CreateVersion7()),
            "CAM-M",
            "7700000000011",
            0,
            valueIds ?? [],
            // USD primero a propósito: el orden de catálogo es COP, USD.
            new Dictionary<string, decimal> { ["USD"] = 100m, ["COP"] = 400_000m },
            [
                new SellableVariantScale(Guid.CreateVersion7(), 10, 19, 20m, PriceScaleRestriction.PackagingUnit, null, false),
                new SellableVariantScale(Guid.CreateVersion7(), 1, 9, 10m, PriceScaleRestriction.Multiple, 3, true),
            ],
            [6, 12],
            galleryFileId);

    // El selector del listado arma lo mismo que el detalle desde la lectura proyectada:
    // nombre visible con los valores, precios en orden de catálogo, escalas por FromUnit con sus
    // finales y el texto de la restricción.
    [Fact]
    public void SellableVariantMapsNameAndScalesLikeTheDetail()
    {
        var medium = Guid.CreateVersion7();
        var variant = Sellable(valueIds: [medium]);

        var dto = variant.ToSellableDto(
            "Camiseta",
            new Dictionary<Guid, string> { [medium] = "M" },
            mainImageUrl: null,
            ProductReadLookups.Empty(TenantId));

        Assert.Equal(variant.Id.Value, dto.Id);
        Assert.Equal("Camiseta – M", dto.Name);
        Assert.Equal("CAM-M", dto.Code);
        Assert.Equal("7700000000011", dto.Barcode);
        Assert.Equal(["COP", "USD"], dto.Prices.Keys);
        Assert.Equal([6, 12], dto.PackagingUnits);
        Assert.Equal([1, 10], dto.PriceScales.Select(scale => scale.FromUnit));
        var multiple = dto.PriceScales.First();
        Assert.Equal("multiple", multiple.Restriction);
        Assert.Equal(3, multiple.Multiple);
        Assert.True(multiple.AllowGrouping);
        Assert.Equal(new Dictionary<string, decimal> { ["COP"] = 360_000m, ["USD"] = 90m }, multiple.Finals);
        Assert.Equal("packaging_unit", dto.PriceScales.Last().Restriction);
        Assert.Null(dto.PriceScales.Last().Multiple);
    }

    // Sin foto propia, la principal del producto; con ella, la suya. Una foto propia que no se pudo
    // resolver no cae a la principal (mismo criterio que el detalle).
    [Fact]
    public void SellableVariantImageIsItsOwnPhotoOrTheMainOne()
    {
        var fileId = Guid.CreateVersion7();
        var lookups = ProductReadLookups.Empty(TenantId) with
        {
            Images = new Dictionary<Guid, ProductImageRef>
            {
                [fileId] = new(fileId, TenantId, "image/png", true, "https://cdn.qep.test/own.png")
            }
        };
        var names = new Dictionary<Guid, string>();

        Assert.Equal(
            "https://cdn.qep.test/own.png",
            Sellable(galleryFileId: fileId).ToSellableDto("Camiseta", names, "https://cdn.qep.test/main.png", lookups).ImageUrl);
        Assert.Equal(
            "https://cdn.qep.test/main.png",
            Sellable().ToSellableDto("Camiseta", names, "https://cdn.qep.test/main.png", lookups).ImageUrl);
        Assert.Null(
            Sellable(galleryFileId: Guid.CreateVersion7())
                .ToSellableDto("Camiseta", names, "https://cdn.qep.test/main.png", lookups).ImageUrl);
    }

    // Spec 2026-12-03 miniaturas-producto: la miniatura de la variante es la de su foto propia o, sin ella, la de la principal.
    [Fact]
    public void SellableVariantThumbnailIsItsOwnOrTheMainOne()
    {
        var fileId = Guid.CreateVersion7();
        var lookups = ProductReadLookups.Empty(TenantId) with
        {
            Images = new Dictionary<Guid, ProductImageRef>
            {
                [fileId] = new(fileId, TenantId, "image/png", true, "https://cdn.qep.test/own.png", "https://cdn.qep.test/own-thumb.webp")
            }
        };
        var names = new Dictionary<Guid, string>();

        Assert.Equal(
            "https://cdn.qep.test/own-thumb.webp",
            Sellable(galleryFileId: fileId)
                .ToSellableDto("Camiseta", names, "https://cdn.qep.test/main.png", lookups, "https://cdn.qep.test/main-thumb.webp")
                .ThumbnailUrl);
        Assert.Equal(
            "https://cdn.qep.test/main-thumb.webp",
            Sellable()
                .ToSellableDto("Camiseta", names, "https://cdn.qep.test/main.png", lookups, "https://cdn.qep.test/main-thumb.webp")
                .ThumbnailUrl);
    }

    // D-4: una foto propia sin miniatura no cae a la miniatura de la principal (mostraría otra foto).
    [Fact]
    public void AnOwnPhotoWithoutThumbnailGivesNull()
    {
        var fileId = Guid.CreateVersion7();
        var lookups = ProductReadLookups.Empty(TenantId) with
        {
            Images = new Dictionary<Guid, ProductImageRef>
            {
                [fileId] = new(fileId, TenantId, "image/png", true, "https://cdn.qep.test/own.png", ThumbnailPublicUrl: null)
            }
        };

        var dto = Sellable(galleryFileId: fileId)
            .ToSellableDto(
                "Camiseta", new Dictionary<Guid, string>(), "https://cdn.qep.test/main.png", lookups,
                "https://cdn.qep.test/main-thumb.webp");

        Assert.Equal("https://cdn.qep.test/own.png", dto.ImageUrl);
        Assert.Null(dto.ThumbnailUrl);
    }

    // La miniatura sigue la misma regla de tenant y disponibilidad que la imagen.
    [Fact]
    public void ThumbnailUrlOfHidesAFileThatIsNotAvailableOrIsFromAnotherTenant()
    {
        var available = Guid.CreateVersion7();
        var quarantined = Guid.CreateVersion7();
        var foreign = Guid.CreateVersion7();
        var lookups = ProductReadLookups.Empty(TenantId) with
        {
            Images = new Dictionary<Guid, ProductImageRef>
            {
                [available] = new(available, TenantId, "image/png", true, "https://cdn.qep.test/ok.png", "https://cdn.qep.test/ok-t.webp"),
                [quarantined] = new(quarantined, TenantId, "image/png", false, "https://cdn.qep.test/bad.png", "https://cdn.qep.test/bad-t.webp"),
                [foreign] = new(foreign, Guid.CreateVersion7(), "image/png", true, "https://cdn.qep.test/other.png", "https://cdn.qep.test/other-t.webp"),
            }
        };

        Assert.Equal("https://cdn.qep.test/ok-t.webp", lookups.ThumbnailUrlOf(available));
        Assert.Null(lookups.ThumbnailUrlOf(quarantined));
        Assert.Null(lookups.ThumbnailUrlOf(foreign));
        Assert.Null(lookups.ThumbnailUrlOf(null));
    }

    // Un archivo en cuarentena o pendiente tiene PublicUrl si alguna vez se publicó, pero no se
    // muestra: misma regla que CatalogVariantReads.ImageUrlOf, que usan las líneas y el POS. Uno de
    // otro tenant tampoco. El disponible y del tenant sí.
    [Fact]
    public void UrlOfHidesAFileThatIsNotAvailableOrIsFromAnotherTenant()
    {
        var available = Guid.CreateVersion7();
        var quarantined = Guid.CreateVersion7();
        var foreign = Guid.CreateVersion7();
        var lookups = ProductReadLookups.Empty(TenantId) with
        {
            Images = new Dictionary<Guid, ProductImageRef>
            {
                [available] = new(available, TenantId, "image/png", true, "https://cdn.qep.test/ok.png"),
                [quarantined] = new(quarantined, TenantId, "image/png", false, "https://cdn.qep.test/bad.png"),
                [foreign] = new(foreign, Guid.CreateVersion7(), "image/png", true, "https://cdn.qep.test/other.png"),
            }
        };

        Assert.Equal("https://cdn.qep.test/ok.png", lookups.UrlOf(available));
        Assert.Null(lookups.UrlOf(quarantined));
        Assert.Null(lookups.UrlOf(foreign));
        Assert.Null(lookups.UrlOf(null));
    }

    // En el detalle: la principal en cuarentena no da URL ni a la portada, ni a su fila de galería,
    // ni a la variante que cae a la principal; el fileId sigue viajando para el PUT.
    [Fact]
    public void TheDetailDoesNotExposeAQuarantinedMainPhoto()
    {
        var quarantined = Guid.CreateVersion7();
        var product = Product.Create(
            ProductId.New(),
            TenantId,
            "Vela de soja",
            ProductDetails.Empty,
            new ProductVariantInput
            {
                Code = "VS-001",
                Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = 45_000m } }
            },
            [quarantined],
            Now);
        var lookups = ProductReadLookups.Empty(TenantId) with
        {
            Images = new Dictionary<Guid, ProductImageRef>
            {
                [quarantined] = new(quarantined, TenantId, "image/png", false, "https://cdn.qep.test/bad.png"),
            }
        };

        var dto = product.ToDto(lookups);

        Assert.Equal(quarantined, dto.ImageFileId);
        Assert.Null(dto.ImageUrl);
        var image = Assert.Single(dto.Gallery);
        Assert.Equal(quarantined, image.FileId);
        Assert.Null(image.Url);
        Assert.Null(Assert.Single(dto.Variants).ImageUrl);
    }

    // Un valor sin nombre (la opción ya no está en la biblioteca) no rompe el selector: el nombre
    // queda corto, como en el detalle.
    [Fact]
    public void SellableVariantOmitsAValueWithoutName()
    {
        var known = Guid.CreateVersion7();
        var variant = Sellable(valueIds: [known, Guid.CreateVersion7()]);

        var dto = variant.ToSellableDto(
            "Camiseta",
            new Dictionary<Guid, string> { [known] = "M" },
            mainImageUrl: null,
            ProductReadLookups.Empty(TenantId));

        Assert.Equal("Camiseta – M", dto.Name);
    }

    // El listado con variantes topa la página en 50 (peor caso 102.400 variantes); sin ellas, el
    // tope sigue en 200. Lo topado es la página, no el pedido: la respuesta trae el pageSize aplicado.
    [Fact]
    public void PageSizeWithVariantsIsCappedAtFifty()
    {
        Assert.Equal(50, ProductPaging.NormalizePageSize(200, includeVariants: true));
        Assert.Equal(40, ProductPaging.NormalizePageSize(40, includeVariants: true));
        Assert.Equal(50, ProductPaging.NormalizePageSize(0, includeVariants: true));
        Assert.Equal(200, ProductPaging.NormalizePageSize(500));
        Assert.Equal(200, ProductPaging.NormalizePageSize(200));
    }

    // BFF: the screen tells «you cannot see it» (null) from «it has none» ({}), so the map is
    // never null for a reader and never present for anyone else.
    [Fact]
    public void CostsAreNullWithoutReadAndAMapWithIt()
    {
        var noCosts = ProductWithCosts(null);
        var withCosts = ProductWithCosts(new Dictionary<string, decimal> { ["USD"] = 3m, ["COP"] = 12_000m });

        Assert.Null(Assert.Single(withCosts.ToDto(ProductReadLookups.Empty(TenantId)).Variants).Costs);

        var empty = Assert.Single(noCosts.ToDto(ProductReadLookups.Empty(TenantId) with { IncludeCosts = true }).Variants).Costs;
        Assert.NotNull(empty);
        Assert.Empty(empty);

        var costs = Assert.Single(withCosts.ToDto(ProductReadLookups.Empty(TenantId) with { IncludeCosts = true }).Variants).Costs;
        Assert.Equal(["COP", "USD"], costs!.Keys);
    }

    // Spec 2026-11-19: the list variant carries costs with the detail's semantics — null without
    // read (even if the reading loaded them), {} without costs, catalogue order with them.
    [Fact]
    public void SellableVariantCostsFollowTheDetailSemantics()
    {
        var names = new Dictionary<Guid, string>();
        var reader = ProductReadLookups.Empty(TenantId) with { IncludeCosts = true };
        var withCosts = Sellable() with
        {
            Costs = new Dictionary<string, decimal> { ["USD"] = 3m, ["COP"] = 12_000m }
        };

        Assert.Null(withCosts.ToSellableDto("Camiseta", names, null, ProductReadLookups.Empty(TenantId)).Costs);

        var empty = Sellable().ToSellableDto("Camiseta", names, null, reader).Costs;
        Assert.NotNull(empty);
        Assert.Empty(empty);

        var costs = withCosts.ToSellableDto("Camiseta", names, null, reader).Costs;
        Assert.Equal(["COP", "USD"], costs!.Keys);
        Assert.Equal(12_000m, costs["COP"]);
    }

    private static Product ProductWithCosts(IReadOnlyDictionary<string, decimal>? costs) =>
        Product.Create(
            ProductId.New(), TenantId, "Vela", ProductDetails.Empty,
            new ProductVariantInput
            {
                Code = "VS-001",
                Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = 1m } },
                Costs = costs,
            }, [], Now);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(7, 7)]
    [InlineData(10737418, 10737418)]
    [InlineData(10737419, 10737418)]
    [InlineData(21474837, 10737418)]
    [InlineData(2147483647, 10737418)]
    public void ThePageStaysInRange(int requested, int expected) =>
        Assert.Equal(expected, ProductPaging.NormalizePage(requested));
}
