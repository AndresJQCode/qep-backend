using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using FluentValidation;
using Modules.Pos.Application;
using Modules.Pos.Domain;
using static Modules.Pos.UnitTests.PosFixtures;

namespace Modules.Pos.UnitTests;

public sealed class ProductAndPreviewHandlersTests
{
    private static readonly string[] Seller = [PosPermissions.SaleCreate];
    private static readonly string[] Discounter = [PosPermissions.SaleCreate, PosPermissions.SaleDiscount];

    private static SearchPosProductsHandler Search(PosTestBed bed, params string[] permissions) =>
        new(bed.Products, bed.Sessions, bed.Memberships, bed.DefaultCurrency, bed.Context(permissions),
            new SearchPosProductsValidator());

    private static FindPosProductByCodeHandler ByCode(PosTestBed bed, params string[] permissions) =>
        new(bed.Products, bed.Sessions, bed.Memberships, bed.DefaultCurrency, bed.Context(permissions),
            new FindPosProductByCodeValidator());

    private static PreviewPosSaleHandler Preview(PosTestBed bed, params string[] permissions) =>
        new(bed.Products, bed.Sessions, bed.Memberships, bed.DefaultCurrency, bed.PriceRounding, bed.Context(permissions),
            new PreviewPosSaleValidator());

    private static PosPreviewLineRequest[] WorkedExampleCart() =>
    [
        new(Shampoo, 2m, 10m),
        new(Avena, 1.5m, 0m),
        new(Jabon, 3m, 0m),
    ];

    [Fact]
    public async Task SearchMarksAProductWithoutAPesoPriceAsUnsellable()
    {
        var bed = new PosTestBed();
        bed.Products.Add("SH-400", "Shampoo 400 ml", 11_900m, 19);
        bed.Products.Add("CR-77", "Crema", null, 19);

        var page = await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken);

        Assert.Equal(2, page.Total);
        var shampoo = page.Items.SelectMany(item => item.Variants).Single(item => item.Code == "SH-400");
        var cream = page.Items.SelectMany(item => item.Variants).Single(item => item.Code == "CR-77");
        Assert.True(shampoo.Sellable);
        Assert.Null(shampoo.UnsellableReason);
        Assert.Equal(11_900m, shampoo.UnitPrice);
        Assert.False(cream.Sellable);
        Assert.Equal("PriceMissing", cream.UnsellableReason);
        Assert.Null(cream.UnitPrice);
    }

    // Spec 2026-12-03 miniaturas-pos-mayorista (R3): la miniatura del adaptador llega tal cual, en la tarjeta, en su variante y en el
    // escáner; sin miniatura viaja null (no se reemplaza por el original en el backend).
    [Fact]
    public async Task SearchAndByCodeCarryTheThumbnailAsTheLookupResolvedIt()
    {
        var bed = new PosTestBed();
        bed.Products.Add(
            "SH-400", "Shampoo 400 ml", 11_900m, 19, imageUrl: "https://cdn.example.co/s.png", thumbnailUrl: "https://cdn.example.co/s-t.webp");
        bed.Products.Add("CR-77", "Crema", 5_000m, 19, imageUrl: "https://cdn.example.co/c.png");

        var page = await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken);
        var scanned = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "SH-400"), TestContext.Current.CancellationToken);
        var scannedWithout = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "CR-77"), TestContext.Current.CancellationToken);

        var shampoo = page.Items.Single(item => item.Name == "Shampoo 400 ml");
        var cream = page.Items.Single(item => item.Name == "Crema");
        Assert.Equal(("https://cdn.example.co/s.png", "https://cdn.example.co/s-t.webp"), (shampoo.ImageUrl, shampoo.ThumbnailUrl));
        Assert.Equal("https://cdn.example.co/s-t.webp", Assert.Single(shampoo.Variants).ThumbnailUrl);
        Assert.Equal("https://cdn.example.co/s-t.webp", scanned.ThumbnailUrl);
        Assert.Null(cream.ThumbnailUrl);
        Assert.Null(Assert.Single(cream.Variants).ThumbnailUrl);
        Assert.Null(scannedWithout.ThumbnailUrl);
        Assert.Equal("https://cdn.example.co/c.png", scannedWithout.ImageUrl);
    }

    [Fact]
    public async Task ByCodeIsExactAndReturnsAnInactiveProductMarked()
    {
        var bed = new PosTestBed();
        bed.Products.Add("SH-400", "Shampoo 400 ml", 11_900m, 19);
        bed.Products.Add("JB-09", "Jabón viejo", 2_000m, 5, active: false);

        var found = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "SH-400"), TestContext.Current.CancellationToken);
        var inactive = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "JB-09"), TestContext.Current.CancellationToken);
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "sh-400"), TestContext.Current.CancellationToken));

        Assert.True(found.Sellable);
        Assert.False(inactive.Sellable);
        Assert.Equal("Inactive", inactive.UnsellableReason);
        Assert.Equal("pos.product.not_found", missing.Code);
    }

    // Spec 2026-10-26 §3.4: el handler no resuelve categorías; le pasa el id al adaptador, que expande las descendientes.
    [Fact]
    public async Task SearchForwardsTheCategoryToTheLookup()
    {
        var bed = new PosTestBed();
        var categoryId = Guid.CreateVersion7();

        await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40, categoryId), TestContext.Current.CancellationToken);

        Assert.Equal(categoryId, bed.Products.LastCategoryId);
    }

    [Fact]
    public async Task ProductReadsNeedTheSalePermission()
    {
        var bed = new PosTestBed();

        await Assert.ThrowsAsync<RequestForbiddenException>(() => Search(bed, PosPermissions.SaleRead).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => ByCode(bed, PosPermissions.SaleRead).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "SH-400"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SearchAndByCodeValidateTheirInputs()
    {
        var bed = new PosTestBed();

        await Assert.ThrowsAsync<ValidationException>(() => Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 61), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ValidationException>(() => ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, " "), TestContext.Current.CancellationToken));
        // El tope es el del código de barras (64), no el del Code (60): un código de barras válido de
        // 61 a 64 caracteres se busca, y si no existe es 404, no 422.
        await Assert.ThrowsAsync<ValidationException>(() => ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, new string('X', 65)), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, new string('X', 64)), TestContext.Current.CancellationToken));
    }

    // Spec 2026-10-20 §5: el escáner busca primero el código de barras y responde la variante, con
    // su id, el de su producto y su nombre visible; el carrito la guarda por VariantId.
    [Fact]
    public async Task ByCodeReturnsTheVariantWithItsVisibleName()
    {
        var bed = new PosTestBed();
        var shirt = Guid.CreateVersion7();
        var sizeL = Guid.CreateVersion7();
        bed.Products.Add("CAM-M", "Camiseta – M", 30_000m, 19, id: shirt, productName: "Camiseta", barcode: "7701234000011");
        bed.Products.Add("CAM-L", "Camiseta – L", 32_000m, 19, id: sizeL, productId: shirt, barcode: "7701234000028");

        var found = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "7701234000028"), TestContext.Current.CancellationToken);

        Assert.Equal(
            (sizeL, shirt, "CAM-L", (string?)"7701234000028", "Camiseta – L", (decimal?)32_000m, true),
            (found.VariantId, found.ProductId, found.Code, found.Barcode, found.Name, found.UnitPrice, found.Sellable));
    }

    // La cuadrícula recibe productos, cada uno con sus variantes ya resueltas en la moneda de la caja:
    // el selector de opciones no hace otra llamada (BFF, spec 2026-10-20 §5).
    [Fact]
    public async Task SearchReturnsProductsWithTheirVariantsPricedInTheSessionCurrency()
    {
        var bed = new PosTestBed();
        bed.OpenSessionInStore(currency: "USD");
        var shirt = Guid.CreateVersion7();
        var sizeL = Guid.CreateVersion7();
        bed.Products.Add("CAM-M", "Camiseta – M", 30_000m, 19, id: shirt, productName: "Camiseta", priceUsd: 8m, hasOptions: true);
        bed.Products.Add("CAM-L", "Camiseta – L", 32_000m, 19, id: sizeL, productId: shirt, hasOptions: true);
        bed.Products.Add("SH-400", "Shampoo 400 ml", 11_900m, 19, id: Shampoo, priceUsd: 3m);

        var page = await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken);

        Assert.Equal(2, page.Total);
        var card = page.Items.Single(item => item.ProductId == shirt);
        Assert.Equal(("Camiseta", true), (card.Name, card.HasOptions));
        Assert.Equal(
            [(shirt, shirt, "Camiseta – M", (decimal?)8m, true, (string?)null), (sizeL, shirt, "Camiseta – L", null, false, "PriceMissing")],
            card.Variants.Select(variant => (variant.VariantId, variant.ProductId, variant.Name, variant.UnitPrice, variant.Sellable, variant.UnsellableReason)));
        var shampoo = page.Items.Single(item => item.ProductId == Shampoo);
        Assert.False(shampoo.HasOptions);
        Assert.Equal(Shampoo, Assert.Single(shampoo.Variants).VariantId);
    }

    // Dos tallas del mismo producto en el carrito son dos líneas del preview, cada una con su precio;
    // el preview no las junta por producto.
    [Fact]
    public async Task PreviewTwoSizesOfTheSameProductAreTwoLines()
    {
        var bed = new PosTestBed();
        var shirt = Guid.CreateVersion7();
        var sizeL = Guid.CreateVersion7();
        bed.Products.Add("CAM-M", "Camiseta – M", 30_000m, 19, id: shirt, productName: "Camiseta");
        bed.Products.Add("CAM-L", "Camiseta – L", 32_000m, 19, id: sizeL, productId: shirt);

        var preview = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(shirt, 1m, 0m), new(sizeL, 2m, 0m)]), TestContext.Current.CancellationToken);

        Assert.Equal(
            [(shirt, (Guid?)shirt, "Camiseta – M", 30_000m), (sizeL, shirt, "Camiseta – L", 64_000m)],
            preview.Lines.Select(line => (line.VariantId, line.ProductId, line.Name, line.LineTotal)));
        Assert.Equal(94_000m, preview.Total);
    }

    [Fact]
    public async Task PreviewComputesTheWorkedExampleOnTheServer()
    {
        var bed = new PosTestBed();
        bed.AddWorkedExampleProducts();

        var preview = await Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, WorkedExampleCart()), TestContext.Current.CancellationToken);

        Assert.Equal(34_042.86m, preview.Subtotal);
        Assert.Equal(3_847.14m, preview.TaxAmount);
        Assert.Equal(2_380m, preview.DiscountAmount);
        Assert.Equal(37_890m, preview.Total);
        Assert.False(preview.ZeroTotalNotAllowed);
        var shampoo = preview.Lines[0];
        Assert.Equal("SH-400", shampoo.Code);
        Assert.Equal(11_900m, shampoo.UnitPrice);
        Assert.Equal(19, shampoo.TaxPercentage);
        Assert.Equal((2_380m, 3_420m, 18_000m, 21_420m), (shampoo.DiscountAmount, shampoo.TaxAmount, shampoo.Subtotal, shampoo.LineTotal));
    }

    // Spec 2026-11-17 R4: en una caja de empresa sin IVA la tasa efectiva es 0 y el total es el precio de lista.
    [Fact]
    public async Task APreviewOfACashSessionWithoutVatHasNoTax()
    {
        var bed = new PosTestBed();
        bed.AddWorkedExampleProducts();
        bed.OpenSessionInStore(chargesVat: false);

        var preview = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 1m, 0m)]), TestContext.Current.CancellationToken);

        var line = Assert.Single(preview.Lines);
        Assert.Equal((0, 0m, 11_900m), (line.TaxPercentage, line.TaxAmount, line.LineTotal));
        Assert.Equal((0m, 11_900m), (preview.TaxAmount, preview.Total));
    }

    // Spec 2026-11-17 R4: la búsqueda y el escaneo dan la tasa con que la caja cobra, no la del producto. El carrito del
    // frontend toma de ahí su expectedTaxPercentage: con la del producto, cada línea de una caja sin IVA saldría con un
    // aviso «El IVA cambió del 19 % al 0 %» hasta que la vista previa la corrige.
    [Fact]
    public async Task SearchAndByCodeInACashSessionWithoutVatAnswerTheEffectiveRate()
    {
        var bed = new PosTestBed();
        bed.Products.Add("SH-400", "Shampoo 400 ml", 11_900m, 19, id: Shampoo, barcode: "7701234000011");
        bed.OpenSessionInStore(chargesVat: false);

        var page = await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken);
        var found = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "7701234000011"), TestContext.Current.CancellationToken);
        var preview = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 1m, 0m)]), TestContext.Current.CancellationToken);

        Assert.Equal(0, Assert.Single(Assert.Single(page.Items).Variants).TaxPercentage);
        Assert.Equal(0, found.TaxPercentage);
        // Lo que el carrito espera es lo que la vista previa cobra: sin diferencia no hay aviso ni pos.sale.price_changed.
        Assert.Equal(found.TaxPercentage, Assert.Single(preview.Lines).TaxPercentage);
    }

    [Fact]
    public async Task SearchAndByCodeInACashSessionWithVatAnswerTheProductRate()
    {
        var bed = new PosTestBed();
        bed.Products.Add("SH-400", "Shampoo 400 ml", 11_900m, 19, id: Shampoo, barcode: "7701234000011");
        bed.OpenSessionInStore();

        var page = await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken);
        var found = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "7701234000011"), TestContext.Current.CancellationToken);

        Assert.Equal(19, Assert.Single(Assert.Single(page.Items).Variants).TaxPercentage);
        Assert.Equal(19, found.TaxPercentage);
    }

    // Spec 2026-10-27: la vista previa lee la regla del tenant en cada llamada.
    [Fact]
    public async Task ThePreviewUsesTheTenantRule()
    {
        var bed = new PosTestBed();
        var item = Guid.CreateVersion7();
        bed.Products.Add("KIT-1", "Kit", 40_000m, 0, priceUsd: 13.19m, id: item);
        bed.OpenSessionInStore(currency: "USD");
        bed.PriceRounding.Rule = new PriceRounding(2, PriceRoundingMode.Up);

        var preview = await Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(item, 10m, 15m)]), TestContext.Current.CancellationToken);

        Assert.Equal(112.20m, preview.Lines[0].LineTotal);
        Assert.Equal(112.20m, preview.Total);
    }

    // Fix 2026-10-14: la vista previa cobra lo mismo que la venta y que la cotización en COP.
    [Fact]
    public async Task PreviewChargesTheDiscountedUnitPriceInWholePesos()
    {
        var bed = new PosTestBed();
        var keratina = Guid.CreateVersion7();
        bed.Products.Add("7703", "Kit keratina 120 ml", 35_000m, 19, id: keratina);

        var preview = await Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(keratina, 100m, 33.33m)]), TestContext.Current.CancellationToken);

        Assert.Equal(2_333_500m, preview.Total);
        Assert.Equal(2_333_500m, preview.Lines[0].LineTotal);
    }

    // Un producto borrado vuelve NotFound y fuera de los totales, no como 422 (spec, decisión 34).
    [Fact]
    public async Task PreviewKeepsUnsellableLinesOutOfTheTotals()
    {
        var bed = new PosTestBed();
        bed.Products.Add("SH-400", "Shampoo 400 ml", 11_900m, 19, id: Shampoo);
        bed.Products.Add("AV-01", "Avena granel (kg)", 5_000m, 0, active: false, id: Avena);
        bed.Products.Add("JB-03", "Jabón", null, 5, id: Jabon);
        var gone = Guid.CreateVersion7();

        var preview = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 1m, 0m), new(Avena, 1m, 0m), new(Jabon, 1m, 0m), new(gone, 1m, 0m)]),
            TestContext.Current.CancellationToken);

        Assert.Equal(11_900m, preview.Total);
        Assert.Equal(
            new[] { (true, (string?)null), (false, "Inactive"), (false, "PriceMissing"), (false, "NotFound") },
            preview.Lines.Select(line => (line.Sellable, line.UnsellableReason)).ToArray());
        var notFound = preview.Lines[3];
        Assert.Equal((gone, (Guid?)null), (notFound.VariantId, notFound.ProductId));
        Assert.Null(notFound.Code);
        Assert.Null(notFound.Name);
        Assert.Equal(0m, notFound.LineTotal);
    }

    // La vista previa cotiza en la moneda con la que el POST va a cobrar: la de la caja abierta.
    [Fact]
    public async Task PreviewInAUsdSessionPricesWithTheUsdListAndMarksAProductWithoutIt()
    {
        var bed = new PosTestBed();
        bed.OpenSessionInStore(currency: "USD");
        bed.Products.Add("SH-400", "Shampoo 400 ml", 40_000m, 0, id: Shampoo, priceUsd: 10m);
        bed.Products.Add("JB-03", "Jabón", 2_990m, 0, id: Jabon);

        var preview = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 2m, 0m), new(Jabon, 1m, 0m)]),
            TestContext.Current.CancellationToken);

        Assert.Equal(20m, preview.Total);
        Assert.Equal(10m, preview.Lines[0].UnitPrice);
        Assert.Equal((false, "PriceMissing", (decimal?)null), (preview.Lines[1].Sellable, preview.Lines[1].UnsellableReason, preview.Lines[1].UnitPrice));
    }

    // Sin caja todavía, el catálogo se muestra en la moneda con la que se abriría: la del tenant.
    [Fact]
    public async Task SearchWithoutASessionPricesInTheTenantDefaultCurrency()
    {
        var bed = new PosTestBed { DefaultCurrency = new FakeTenantDefaultCurrency("USD") };
        bed.Products.Add("SH-400", "Shampoo 400 ml", 40_000m, 0, priceUsd: 10m);
        bed.Products.Add("CR-77", "Crema", 25_000m, 19);

        var page = await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken);

        var shampoo = page.Items.SelectMany(item => item.Variants).Single(item => item.Code == "SH-400");
        var cream = page.Items.SelectMany(item => item.Variants).Single(item => item.Code == "CR-77");
        Assert.Equal(10m, shampoo.UnitPrice);
        Assert.True(shampoo.Sellable);
        Assert.Equal((false, "PriceMissing", (decimal?)null), (cream.Sellable, cream.UnsellableReason, cream.UnitPrice));
    }

    // La caja abierta manda sobre la moneda vigente del tenant: se congeló al abrir.
    [Fact]
    public async Task ByCodeWithAnOpenSessionPricesInTheSessionCurrencyNotTheTenantDefault()
    {
        var bed = new PosTestBed { DefaultCurrency = new FakeTenantDefaultCurrency("USD") };
        bed.OpenSessionInStore(currency: "COP");
        bed.Products.Add("SH-400", "Shampoo 400 ml", 40_000m, 0, priceUsd: 10m);

        var found = await ByCode(bed, Seller).HandleAsync(
            new FindPosProductByCodeQuery(TenantId, "SH-400"), TestContext.Current.CancellationToken);

        Assert.Equal(40_000m, found.UnitPrice);
        Assert.True(found.Sellable);
    }

    // Review Focus 2.
    [Fact]
    public async Task PreviewWithTheSameProductTwiceReturnsTwoLines()
    {
        var bed = new PosTestBed();
        bed.Products.Add("SH-400", "Shampoo 400 ml", 11_900m, 19, id: Shampoo);

        var preview = await Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 1m, 10m), new(Shampoo, 1m, 0m)]),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, preview.Lines.Count);
        Assert.Equal(10_710m + 11_900m, preview.Total);
    }

    [Fact]
    public async Task PreviewWithADiscountWithoutThePermissionIs403()
    {
        var bed = new PosTestBed();
        bed.AddWorkedExampleProducts();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, WorkedExampleCart()), TestContext.Current.CancellationToken));

        Assert.Equal("pos.sale.discount_not_allowed", error.Code);
    }

    // La caja ve el mismo 422 que daría el POST antes de cobrar, con el mismo código.
    [Fact]
    public async Task PreviewRejectsATotalThatDoesNotFitLikeTheSale()
    {
        var bed = new PosTestBed();
        bed.Products.Add("SH-400", "Shampoo 400 ml", 20_000_000m, 19, id: Shampoo);

        var error = await Assert.ThrowsAsync<PosDomainException>(() => Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 99_999m, 0m)]), TestContext.Current.CancellationToken));

        Assert.Equal("pos.sale.total_too_large", error.Code);
    }

    // Un carrito con productos a precio 0 se tiene que poder dibujar; lo que no se puede es cobrarlo.
    [Fact]
    public async Task PreviewFlagsAZeroTotalWithoutTheDiscountPermission()
    {
        var bed = new PosTestBed();
        bed.Products.Add("MU-00", "Muestra gratis", 0m, 0, id: Shampoo);

        var seller = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 1m, 0m)]), TestContext.Current.CancellationToken);
        var discounter = await Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo, 1m, 0m)]), TestContext.Current.CancellationToken);

        Assert.True(seller.ZeroTotalNotAllowed);
        Assert.False(discounter.ZeroTotalNotAllowed);
    }

    // Spec literal (preflight F-13): total 0 sin pos.sale.discount se marca aunque ninguna línea sea
    // vendible; "Cobrar" ya está bloqueado por su propio motivo, pero el flag no depende de eso.
    [Fact]
    public async Task PreviewFlagsZeroWhenNoLineIsSellableAndTheCallerCannotDiscount()
    {
        var bed = new PosTestBed();

        var seller = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Guid.CreateVersion7(), 1m, 0m)]), TestContext.Current.CancellationToken);
        var discounter = await Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Guid.CreateVersion7(), 1m, 0m)]), TestContext.Current.CancellationToken);

        Assert.True(seller.ZeroTotalNotAllowed);
        Assert.False(discounter.ZeroTotalNotAllowed);
    }

    [Theory]
    [InlineData("1.005", "0")]
    [InlineData("0", "0")]
    [InlineData("100000", "0")]
    [InlineData("1", "100.5")]
    [InlineData("1", "7.005")]
    public async Task PreviewRejectsQuantityOrDiscountOutOfRangeOrScale(string quantity, string discount)
    {
        var bed = new PosTestBed();
        bed.AddWorkedExampleProducts();

        await Assert.ThrowsAsync<ValidationException>(() => Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [new(Shampoo,
                decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture),
                decimal.Parse(discount, System.Globalization.CultureInfo.InvariantCulture))]),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PreviewRejectsANullLineAsValidationFailure()
    {
        var bed = new PosTestBed();
        bed.AddWorkedExampleProducts();

        await Assert.ThrowsAsync<ValidationException>(() => Preview(bed, Discounter).HandleAsync(
            new PreviewPosSaleCommand(TenantId, [null!]), TestContext.Current.CancellationToken));
    }

    // Arrastre de B6: sin pos.sale.create, o con otro tenant en la ruta, la vista previa es 403.
    [Fact]
    public async Task PreviewWithoutTheCreatePermissionOrForAnotherTenantIs403()
    {
        var bed = new PosTestBed();
        bed.AddWorkedExampleProducts();
        var cart = new PosPreviewLineRequest[] { new(Shampoo, 1m, 0m) };

        var noPermission = await Assert.ThrowsAsync<RequestForbiddenException>(() => Preview(bed, PosPermissions.SaleRead).HandleAsync(
            new PreviewPosSaleCommand(TenantId, cart), TestContext.Current.CancellationToken));
        var otherTenant = await Assert.ThrowsAsync<RequestForbiddenException>(() => Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(Guid.CreateVersion7(), cart), TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", noPermission.Code);
        Assert.Equal("authorization.denied", otherTenant.Code);
    }

    [Fact]
    public async Task PreviewRejectsAnEmptyCartAndMoreThan200Lines()
    {
        var bed = new PosTestBed();
        bed.AddWorkedExampleProducts();

        var empty = await Assert.ThrowsAsync<ValidationException>(() => Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, []), TestContext.Current.CancellationToken));
        var tooMany = await Assert.ThrowsAsync<ValidationException>(() => Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, Enumerable.Range(0, 201).Select(_ => new PosPreviewLineRequest(Shampoo, 1m, 0m)).ToArray()),
            TestContext.Current.CancellationToken));
        var atTheLimit = await Preview(bed, Seller).HandleAsync(
            new PreviewPosSaleCommand(TenantId, Enumerable.Range(0, 200).Select(_ => new PosPreviewLineRequest(Shampoo, 1m, 0m)).ToArray()),
            TestContext.Current.CancellationToken);

        Assert.Contains(empty.Errors, failure => failure.PropertyName == "Lines");
        Assert.Contains(tooMany.Errors, failure => failure.PropertyName == "Lines");
        Assert.Equal(200, atTheLimit.Lines.Count);
    }

    [Fact]
    public async Task SearchInAnEurTenantPricesInEurAndMarksProductsWithoutItAsUnsellable()
    {
        var bed = new PosTestBed { DefaultCurrency = new FakeTenantDefaultCurrency("EUR") };
        bed.Products.Add("SH-400", "Shampoo 400 ml", null, 0,
            prices: new Dictionary<string, decimal> { ["COP"] = 40_000m, ["EUR"] = 9.5m });
        bed.Products.Add("CR-77", "Crema", 25_000m, 19);

        var page = await Search(bed, Seller).HandleAsync(
            new SearchPosProductsQuery(TenantId, null, 1, 40), TestContext.Current.CancellationToken);

        Assert.Equal(9.5m, page.Items.SelectMany(item => item.Variants).Single(item => item.Code == "SH-400").UnitPrice);
        var cream = page.Items.SelectMany(item => item.Variants).Single(item => item.Code == "CR-77");
        Assert.Equal((false, "PriceMissing", (decimal?)null), (cream.Sellable, cream.UnsellableReason, cream.UnitPrice));
    }
}
