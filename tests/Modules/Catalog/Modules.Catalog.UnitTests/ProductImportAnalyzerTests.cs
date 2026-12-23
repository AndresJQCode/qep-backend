using BuildingBlocks.Domain.Catalog;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using static Modules.Catalog.UnitTests.ImportSheets;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// El análisis compartido de la vista previa y la confirmación (tarjeta 549): lee el archivo, aplica las reglas de fila y las que
/// dependen de otras filas o de la base, y arma el plan sin escribir nada. Los dobles son los del borde (el lector del Excel y el
/// reloj); el repositorio de productos es el de siempre.
/// </summary>
public sealed class ProductImportAnalyzerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static readonly TaxRate Iva19 = TaxRate.Create(TaxRateId.New(), TenantId, "IVA 19%", 19, "IVA", "CO", null, null, Now);
    private static readonly TaxRate Iva5 = TaxRate.Create(TaxRateId.New(), TenantId, "IVA 5%", 5, "IVA", "CO", null, null, Now);
    private static readonly TaxRate Iva5Again = TaxRate.Create(TaxRateId.New(), TenantId, "iva 5%", 5, "IVA", "CO", null, null, Now);
    private static readonly TaxRate Retefuente =
        TaxRate.Create(TaxRateId.New(), TenantId, "Retefuente 2.5%", 2.5m, "Retefuente", "CO", null, null, Now);

    private readonly FakeProductRepository _products = new();
    private readonly List<OptionDefinition> _library = [];

    private ProductImportAnalyzer Analyzer(ExcelProductSheet sheet, params TaxRate[] taxRates) =>
        Analyzer(new ScriptedProductImporter(sheet), taxRates);

    private ProductImportAnalyzer Analyzer(ScriptedProductImporter importer, params TaxRate[] taxRates) =>
        new(
            importer,
            new ExcelProductRowRules(),
            _products,
            new ImportTaxRateRepository(taxRates),
            new ImportOptionRepository([.. _library]),
            new ImportClock(Now.AddHours(1)));

    private Task<ProductImportAnalysis> AnalyzeAsync(ExcelProductSheet sheet, params TaxRate[] taxRates) =>
        Analyzer(sheet, taxRates).AnalyzeAsync(TenantId, new ProductImportFile("productos.xlsx", 2048, Stream.Null), CancellationToken.None);

    // Un producto sin opciones con su variante por defecto.
    private Product Seed(
        string code,
        string name,
        decimal cop,
        string? barcode = null,
        decimal? usd = null,
        string? description = null,
        TaxRateId? taxRateId = null,
        bool active = true,
        string? source = null,
        bool tracksInventory = true,
        ProductKind kind = ProductKind.Physical,
        PriceScaleInput? scale = null)
    {
        var prices = new Dictionary<string, decimal> { ["COP"] = cop };
        if (usd is { } dollars)
        {
            prices["USD"] = dollars;
        }

        var product = Product.Create(
            ProductId.New(),
            TenantId,
            name,
            new ProductDetails { Description = description, TaxRateId = taxRateId, Kind = kind },
            [],
            [
                new ProductVariantInput
                {
                    Code = code,
                    Barcode = barcode,
                    Pricing = new ProductPricing { Prices = prices, Scales = scale is null ? [] : [scale] },
                },
            ],
            [],
            Now,
            externalSource: source,
            tracksInventory: tracksInventory);
        if (!active)
        {
            product.Deactivate(Now);
        }

        _products.Seed(product);
        return product;
    }

    // Un producto con la opción «Talla»: una variante por valor.
    private Product SeedWithSizes(
        string name,
        bool active = true,
        string? source = null,
        PriceScaleInput? scaleOnFirst = null,
        params (string Code, string Size, decimal Cop, bool Active)[] variants)
    {
        var option = OptionDefinition.Create(TenantId, "Talla", [.. variants.Select(variant => variant.Size)], true, Now);
        _library.Add(option);

        var product = Product.Create(
            ProductId.New(),
            TenantId,
            name,
            ProductDetails.Empty,
            [option.Id.Value],
            [
                .. variants.Select((variant, index) => new ProductVariantInput
                {
                    Code = variant.Code,
                    OptionValueIds = [option.Values.Single(value => value.Value == variant.Size).Id],
                    Pricing = new ProductPricing
                    {
                        Prices = new Dictionary<string, decimal> { ["COP"] = variant.Cop },
                        Scales = index == 0 && scaleOnFirst is not null ? [scaleOnFirst] : [],
                    },
                    IsActive = variant.Active,
                }),
            ],
            [],
            Now,
            externalSource: source);
        if (!active)
        {
            product.Deactivate(Now);
        }

        _products.Seed(product);
        return product;
    }

    private static readonly PriceScaleInput TenPercentFromOne = new(1, 9, 10m, PriceScaleRestriction.Multiple, 1);

    private static string[] Brief(IEnumerable<ProductImportRowIssueDto> issues) =>
        issues.Select(issue => $"{issue.RowNumber}:{issue.Code.Replace("catalog.import.row.", string.Empty, StringComparison.Ordinal)}:{issue.Field}").ToArray();

    private static async Task<string> FileErrorAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<CatalogDomainException>(action)).Code;

    // ---- El archivo ----

    [Fact]
    public async Task RejectsAMissingFileAWrongExtensionAndADeclaredSizeOverTenMegabytes()
    {
        var importer = new ScriptedProductImporter(Sheet([Row(2, "A-1", cop: "1")]));
        var analyzer = Analyzer(importer);
        var ct = CancellationToken.None;

        Assert.Equal(
            "catalog.import.file_required",
            await FileErrorAsync(() => analyzer.AnalyzeAsync(TenantId, new ProductImportFile(string.Empty, 1024, Stream.Null), ct)));
        Assert.Equal(
            "catalog.import.file_required",
            await FileErrorAsync(() => analyzer.AnalyzeAsync(TenantId, new ProductImportFile("productos.xlsx", 0, Stream.Null), ct)));
        Assert.Equal(
            "catalog.import.extension_invalid",
            await FileErrorAsync(() => analyzer.AnalyzeAsync(TenantId, new ProductImportFile("productos.csv", 1024, Stream.Null), ct)));
        Assert.Equal(
            "catalog.import.too_large",
            await FileErrorAsync(() => analyzer.AnalyzeAsync(TenantId, new ProductImportFile("productos.xlsx", 10L * 1024 * 1024 + 1, Stream.Null), ct)));

        // Ninguno llegó a abrir el archivo.
        Assert.Equal(0, importer.Reads);
    }

    [Fact]
    public async Task RejectsAnEmptySheet() =>
        Assert.Equal("catalog.import.empty", await FileErrorAsync(() => AnalyzeAsync(Sheet([]))));

    [Fact]
    public async Task RejectsMoreThanAThousandRows()
    {
        var rows = Enumerable.Range(2, 1001).Select(number => Row(number, $"A-{number}", cop: "1"));

        Assert.Equal("catalog.import.too_many_rows", await FileErrorAsync(() => AnalyzeAsync(Sheet(rows))));
    }

    [Fact]
    public async Task AThousandRowsIsStillAccepted()
    {
        var rows = Enumerable.Range(2, 1000).Select(number => Row(number, $"A-{number}", cop: "1"));

        var analysis = await AnalyzeAsync(Sheet(rows));

        Assert.Equal(1000, analysis.TotalRows);
        Assert.Empty(analysis.Errors);
    }

    // ---- Alta o actualización por código ----

    [Fact]
    public async Task ANewCodeCreatesAProductWithoutOptionsAndAnExistingCodeUpdatesItsProduct()
    {
        SeedWithSizes(
            "Camiseta",
            variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true)]);

        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "CAM-S", "Camiseta", variant: "Camiseta – S", cop: "35000"),
                Row(3, "CAM-M", "Camiseta", variant: "Camiseta – M", cop: "32000"),
                Row(4, "VEL-NEW", "Vela nueva", cop: "12000", usd: "3.5", description: "Aroma a lavanda"),
            ]));

        Assert.Empty(analysis.Errors);
        Assert.Equal(
            [(2, "update"), (3, "update"), (4, "create")],
            analysis.ValidRows.Select(row => (row.RowNumber, row.Action)).ToArray());
        Assert.Equal("Camiseta – S", analysis.ValidRows[0].VariantName);
        Assert.Equal("VEL-NEW", analysis.ValidRows[2].Code);
        Assert.Equal("Vela nueva", analysis.ValidRows[2].Name);

        // Un producto actualizado con dos filas, un alta: el plan no escribió nada en el repositorio.
        var update = Assert.Single(analysis.Plan.Updates);
        Assert.True(update.IsChanged);
        Assert.Equal(35_000m, update.Variants.Single(variant => variant.Code == "CAM-S").Pricing.Prices["COP"]);
        Assert.Equal(32_000m, update.Variants.Single(variant => variant.Code == "CAM-M").Pricing.Prices["COP"]);
        Assert.Empty(_products.Added);

        var create = Assert.Single(analysis.Plan.Creates);
        Assert.Equal(4, create.RowNumber);
        Assert.Empty(create.Product.OptionIds);
        var variant = Assert.Single(create.Product.Variants);
        Assert.Equal("VEL-NEW", variant.Code);
        Assert.Equal(12_000m, variant.PriceIn("COP"));
        Assert.Equal(3.5m, variant.PriceIn("USD"));
        Assert.Equal("Aroma a lavanda", create.Product.Description);
        Assert.Equal(ProductKind.Physical, create.Product.Kind);
        Assert.Equal(SalesUnit.Unit, create.Product.SalesUnit);
        Assert.True(create.Product.IsActive);
        Assert.True(create.Product.TracksInventory);
        Assert.False(create.StartsInactive);
    }

    [Fact]
    public async Task AnUpdateKeepsEveryVariantTheFileDoesNotMention()
    {
        SeedWithSizes(
            "Camiseta",
            variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true), ("CAM-L", "L", 34_000m, true)]);

        var analysis = await AnalyzeAsync(Sheet([Row(2, "CAM-M", "Camiseta", cop: "33000")]));

        Assert.Empty(analysis.Errors);
        var update = Assert.Single(analysis.Plan.Updates);
        Assert.Equal(
            [("CAM-S", 30_000m), ("CAM-M", 33_000m), ("CAM-L", 34_000m)],
            update.Variants.Select(variant => (variant.Code, variant.Pricing.Prices["COP"])).ToArray());
        Assert.All(update.Variants, variant => Assert.True(variant.IsActive));
    }

    [Fact]
    public async Task ChangingOnlyTheUsdPriceMarksTheUpdateAsChanged()
    {
        Seed("VEL-001", "Vela", 45_000m, usd: 12.5m);

        var unchanged = await AnalyzeAsync(Sheet([Row(2, "VEL-001", "Vela", cop: "45000", usd: "12.5")]));
        var changed = await AnalyzeAsync(Sheet([Row(2, "VEL-001", "Vela", cop: "45000", usd: "13")]));

        Assert.False(Assert.Single(unchanged.Plan.Updates).IsChanged);
        var update = Assert.Single(changed.Plan.Updates);
        Assert.True(update.IsChanged);
        Assert.Equal(13m, Assert.Single(update.Variants).Pricing.Prices["USD"]);
    }

    [Fact]
    public async Task AnUpdateKeepsTheOwnPhotoOfEachVariant()
    {
        var firstPhoto = Guid.CreateVersion7();
        var secondPhoto = Guid.CreateVersion7();
        _products.Seed(Product.Create(
            ProductId.New(),
            TenantId,
            "Vela",
            ProductDetails.Empty,
            [],
            [
                new ProductVariantInput
                {
                    Code = "VEL-001",
                    Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = 45_000m } },
                    GalleryFileId = secondPhoto,
                },
            ],
            [firstPhoto, secondPhoto],
            Now));

        var analysis = await AnalyzeAsync(Sheet([Row(2, "VEL-001", "Vela", cop: "50000")]));

        Assert.Empty(analysis.Errors);
        var update = Assert.Single(analysis.Plan.Updates);
        Assert.True(update.IsChanged);
        Assert.Equal(secondPhoto, Assert.Single(update.Variants).GalleryFileId);
    }

    // ---- Entre filas y contra la base ----

    [Fact]
    public async Task MarksEveryRowOfARepeatedCodeAndOfARepeatedBarcode()
    {
        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "A-1", cop: "1000"),
                Row(3, "A-1", cop: "1000"),
                Row(4, "B-1", barcode: "7701", cop: "1000"),
                Row(5, "C-1", barcode: "7701", cop: "1000"),
                Row(6, "D-1", barcode: "7702", cop: "1000"),
            ]));

        Assert.Equal(
            ["2:variant_duplicate:Code", "3:variant_duplicate:Code", "4:barcode_duplicate:Barcode", "5:barcode_duplicate:Barcode"],
            Brief(analysis.Errors));
        Assert.Equal([6], analysis.ValidRows.Select(row => row.RowNumber).ToArray());
    }

    [Fact]
    public async Task ABarcodeOfAnotherVariantIsTaken()
    {
        Seed("EXI-1", "Vela", 1_000m, barcode: "7701");
        Seed("EXI-2", "Jabón", 2_000m, barcode: "7702");
        Seed("EXI-4", "Velón", 3_000m, barcode: "7705");
        Seed("EXI-5", "Aceite", 4_000m, barcode: "7706");

        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "NEW-1", cop: "1000", barcode: "7705"),
                Row(3, "EXI-1", "Vela", cop: "1000", barcode: "7701"),
                Row(4, "EXI-2", "Jabón", cop: "2000", barcode: "7706"),
            ]));

        // La fila 3 conserva el código de barras de su propia variante; las otras dos piden el de una ajena.
        Assert.Equal(["2:barcode_taken:Barcode", "4:barcode_taken:Barcode"], Brief(analysis.Errors));
        Assert.Equal([3], analysis.ValidRows.Select(row => row.RowNumber).ToArray());
    }

    [Fact]
    public async Task ResolvesTheTaxRateByNameAndRejectsUnknownAmbiguousOrWithholding()
    {
        var analysis = await AnalyzeAsync(
            Sheet(
            [
                Row(2, "A-1", taxRate: "  iva 19%  ", cop: "1"),
                Row(3, "A-2", taxRate: "IVA 7%", cop: "1"),
                Row(4, "A-3", taxRate: "IVA 5%", cop: "1"),
                Row(5, "A-4", taxRate: "Retefuente 2.5%", cop: "1"),
                Row(6, "A-5", taxRate: null, cop: "1"),
            ]),
            Iva19,
            Iva5,
            Iva5Again,
            Retefuente);

        Assert.Equal(
            ["3:tax_rate_not_found:TaxRate", "4:tax_rate_ambiguous:TaxRate", "5:tax_rate_not_vat:TaxRate"],
            Brief(analysis.Errors));
        Assert.Equal(
            [Iva19.Id, (TaxRateId?)null],
            analysis.Plan.Creates.Select(create => create.Product.TaxRateId).ToArray());
    }

    [Fact]
    public async Task ASameNameWithAnotherPercentageResolvesTheActiveOneWithoutAmbiguity()
    {
        var active = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 19, "IVA", "CO", null, null, Now);
        var inactive = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 16, "IVA", "CO", null, null, Now);
        inactive.Deactivate(Now);

        var analysis = await AnalyzeAsync(Sheet([Row(2, "A-1", taxRate: "IVA", cop: "1")]), inactive, active);

        Assert.Empty(analysis.Errors);
        Assert.Equal(active.Id, Assert.Single(analysis.Plan.Creates).Product.TaxRateId);
    }

    [Fact]
    public async Task TwoActiveRatesWithTheSameNameAreAmbiguous()
    {
        var first = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 19, "IVA", "CO", null, null, Now);
        var second = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 16, "IVA", "CO", null, null, Now);

        var analysis = await AnalyzeAsync(Sheet([Row(2, "A-1", taxRate: "IVA", cop: "1")]), first, second);

        Assert.Equal(["2:tax_rate_ambiguous:TaxRate"], Brief(analysis.Errors));
    }

    [Fact]
    public async Task AnInactiveRateIsAcceptedWhenItIsTheOnlyOne()
    {
        var inactive = TaxRate.Create(TaxRateId.New(), TenantId, "IVA", 16, "IVA", "CO", null, null, Now);
        inactive.Deactivate(Now);

        var analysis = await AnalyzeAsync(Sheet([Row(2, "A-1", taxRate: "IVA", cop: "1")]), inactive);

        Assert.Empty(analysis.Errors);
        Assert.Equal(inactive.Id, Assert.Single(analysis.Plan.Creates).Product.TaxRateId);
    }

    [Fact]
    public async Task AWithholdingRateWithTheSameNameDoesNotCount()
    {
        var vat = TaxRate.Create(TaxRateId.New(), TenantId, "Especial", 19, "IVA", "CO", null, null, Now);
        var withholding = TaxRate.Create(TaxRateId.New(), TenantId, "Especial", 2.5m, "Retefuente", "CO", null, null, Now);

        var analysis = await AnalyzeAsync(Sheet([Row(2, "A-1", taxRate: "Especial", cop: "1")]), withholding, vat);

        Assert.Empty(analysis.Errors);
        Assert.Equal(vat.Id, Assert.Single(analysis.Plan.Creates).Product.TaxRateId);
    }

    [Fact]
    public async Task ACreationNeedsAPriceAndNoVariantNorDiscount()
    {
        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "A-1", cop: null, usd: null),
                Row(3, "A-2", variant: "Grande", cop: "1"),
                Row(4, "A-3", cop: "1", discount: "10"),
            ]));

        Assert.Equal(
            ["2:price_required:Prices", "3:variant_not_supported:Variant", "4:scale_not_found:Discounts.1-9"],
            Brief(analysis.Errors));
        Assert.Empty(analysis.ValidRows);
    }

    [Fact]
    public async Task ADiscountOnlyChangesAnExistingScale()
    {
        Seed("VEL-001", "Vela", 45_000m, scale: TenPercentFromOne);
        Seed("VEL-002", "Jabón", 5_000m);
        Seed("VEL-003", "Velón", 9_000m, scale: new PriceScaleInput(10, 19, 5m, PriceScaleRestriction.Multiple, 1));

        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "VEL-001", "Vela", cop: "45000", discount: "15"),
                Row(3, "VEL-002", "Jabón", cop: "5000", discount: "5"),
                Row(4, "VEL-003", "Velón", cop: "9000", discount: "20"),
            ]));

        // Sin escala en ese rango no hay a quién cambiarle el descuento, y la importación no las crea.
        Assert.Equal(["3:scale_not_found:Discounts.1-9", "4:scale_not_found:Discounts.1-9"], Brief(analysis.Errors));

        // En el rango que sí existe el descuento cambia y la restricción guardada se conserva.
        var update = Assert.Single(analysis.Plan.Updates);
        var scale = Assert.Single(Assert.Single(update.Variants).Pricing.Scales);
        Assert.Equal(new PriceScaleInput(1, 9, 15m, PriceScaleRestriction.Multiple, 1), scale);
    }

    [Fact]
    public async Task RowsOfTheSameProductMustAgreeOnProductFields()
    {
        SeedWithSizes("Camiseta", variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true)]);
        SeedWithSizes("Pantalón", variants: [("PAN-S", "S", 50_000m, true), ("PAN-M", "M", 52_000m, true)]);
        SeedWithSizes("Falda", variants: [("FAL-S", "S", 40_000m, true), ("FAL-M", "M", 42_000m, true)]);

        var analysis = await AnalyzeAsync(
            Sheet(
            [
                Row(2, "CAM-S", "Camiseta", cop: "30000"),
                Row(3, "CAM-M", "Camiseta básica", cop: "32000"),
                Row(4, "PAN-S", "Pantalón", description: "Lino", cop: "50000"),
                Row(5, "PAN-M", "Pantalón", description: "Algodón", cop: "52000"),
                Row(6, "FAL-S", "Falda", taxRate: "IVA 19%", cop: "40000"),
                Row(7, "FAL-M", "Falda", taxRate: "IVA 5%", cop: "42000"),
            ]),
            Iva19,
            Iva5);

        Assert.Equal(
            [
                "2:product_fields_conflict:Name", "3:product_fields_conflict:Name",
                "4:product_fields_conflict:Description", "5:product_fields_conflict:Description",
                "6:product_fields_conflict:TaxRate", "7:product_fields_conflict:TaxRate",
            ],
            Brief(analysis.Errors));
        Assert.Empty(analysis.Plan.Updates);
    }

    [Fact]
    public async Task AnErrorRowIsLeftOutOfValidRowsAndSummary()
    {
        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "A-1", cop: "1000"),
                Row(3, "A-2", cop: "abc"),
                Row(4, "A-3", name: null, cop: "1000"),
                Row(5, "A-4", cop: "1000"),
            ]));

        Assert.Equal(["3:price_invalid:Prices.COP", "4:name_required:Name"], Brief(analysis.Errors));
        Assert.Equal(4, analysis.TotalRows);
        Assert.Equal([2, 5], analysis.ValidRows.Select(row => row.RowNumber).ToArray());
        Assert.Equal(2, analysis.Plan.Creates.Count);
    }

    // ---- Columnas ausentes y celdas vacías ----

    private Product SeedFullProduct() =>
        Seed("VEL-001", "Vela", 45_000m, barcode: "7701", usd: 12.5m, description: "Aroma", taxRateId: Iva19.Id, tracksInventory: false);

    [Fact]
    public async Task AnAbsentColumnKeepsTheSavedValue()
    {
        SeedFullProduct();

        // Sin las columnas opcionales: lo guardado no se toca. Sólo cambia el precio en COP.
        var analysis = await AnalyzeAsync(
            Sheet(
                [Row(2, "VEL-001", "Vela", cop: "50000")],
                hasBarcode: false, hasVariant: false, hasDescription: false, hasStatus: false, hasTaxRate: false, hasTracksInventory: false),
            Iva19);

        Assert.Empty(analysis.Errors);
        var update = Assert.Single(analysis.Plan.Updates);
        Assert.Equal("Aroma", update.Description);
        Assert.Equal(Iva19.Id, update.TaxRateId);
        Assert.Null(update.TracksInventory);
        Assert.True(update.IsActiveAfter);
        var variant = Assert.Single(update.Variants);
        Assert.Equal("7701", variant.Barcode);
        Assert.Equal(50_000m, variant.Pricing.Prices["COP"]);
        Assert.Equal(12.5m, variant.Pricing.Prices["USD"]);
    }

    [Fact]
    public async Task ABlankCellFollowsItsRule()
    {
        SeedFullProduct();

        // Con las columnas presentes y las celdas vacías: la descripción, el código de barras y la tasa se limpian (como el PUT); el
        // precio en USD y «Maneja inventario» conservan lo guardado.
        var analysis = await AnalyzeAsync(
            Sheet([Row(2, "VEL-001", "Vela", cop: "50000", usd: null, barcode: null, description: null, taxRate: null, tracksInventory: null)]),
            Iva19);

        Assert.Empty(analysis.Errors);
        var update = Assert.Single(analysis.Plan.Updates);
        Assert.Null(update.Description);
        Assert.Null(update.TaxRateId);
        Assert.Null(update.TracksInventory);
        var variant = Assert.Single(update.Variants);
        Assert.Null(variant.Barcode);
        Assert.Equal(12.5m, variant.Pricing.Prices["USD"]);
    }

    [Fact]
    public async Task ABlankStatusCountsAsActiveAndABlankInventoryOnACreationTracksIt()
    {
        var analysis = await AnalyzeAsync(Sheet([Row(2, "A-1", cop: "1", status: null, tracksInventory: null)]));

        var create = Assert.Single(analysis.Plan.Creates);
        Assert.False(create.StartsInactive);
        Assert.True(create.Product.TracksInventory);

        var inventoryOff = await AnalyzeAsync(Sheet([Row(2, "A-2", cop: "1", status: "Inactivo", tracksInventory: "No")]));
        var off = Assert.Single(inventoryOff.Plan.Creates);
        Assert.True(off.StartsInactive);
        Assert.False(off.Product.TracksInventory);
    }

    // ---- Ida y vuelta de la exportación ----

    [Fact]
    public async Task TheExportedWorkbookRoundTripsWithoutChanges()
    {
        Seed(
            "VEL-001", "Vela de soja", 45_000m, barcode: "7701", usd: 12.5m, description: "Aroma a lavanda", taxRateId: Iva19.Id,
            scale: TenPercentFromOne);
        SeedWithSizes(
            "Camiseta",
            variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, false)]);
        Seed("JAB-001", "Jabón", 5_000m, active: false);

        // Las filas tal como las escribe la exportación: una por variante, el estado de la fila es el del producto Y la variante.
        var analysis = await AnalyzeAsync(
            Sheet(
            [
                Row(2, "VEL-001", "Vela de soja", barcode: "7701", description: "Aroma a lavanda", status: "Activo", taxRate: "IVA 19%",
                    tracksInventory: "Sí", cop: "45000", usd: "12.5", discount: "10"),
                Row(3, "CAM-S", "Camiseta", variant: "Camiseta – S", status: "Activo", tracksInventory: "Sí", cop: "30000"),
                Row(4, "CAM-M", "Camiseta", variant: "Camiseta – M", status: "Inactivo", tracksInventory: "Sí", cop: "32000"),
                Row(5, "JAB-001", "Jabón", status: "Inactivo", tracksInventory: "Sí", cop: "5000"),
            ]),
            Iva19);

        Assert.Empty(analysis.Errors);
        Assert.Empty(analysis.Plan.Creates);
        Assert.Equal(3, analysis.Plan.Updates.Count);
        Assert.All(analysis.Plan.Updates, update => Assert.False(update.IsChanged));
        Assert.Equal(4, analysis.ValidRows.Count);
        Assert.All(analysis.ValidRows, row => Assert.Equal("update", row.Action));
    }

    // ---- Productos de Shopify ----

    [Fact]
    public async Task AShopifyProductRejectsProtectedChangesAndAcceptsTheRest()
    {
        SeedWithSizes(
            "Camiseta",
            source: "shopify",
            scaleOnFirst: TenPercentFromOne,
            variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true)]);

        // Lo que administra la tienda: el nombre (ambas filas), el código de barras, el precio base y el estado de la variante.
        var protectedChanges = await AnalyzeAsync(Sheet(
            [
                Row(2, "CAM-S", "Otra camiseta", barcode: "7799", cop: "31000", status: "Activo"),
                Row(3, "CAM-M", "Otra camiseta", cop: "32000", status: "Inactivo"),
            ]));

        Assert.Equal(
            [
                "2:managed_externally:Barcode", "2:managed_externally:Name", "2:managed_externally:Prices.COP",
                "3:managed_externally:Name", "3:managed_externally:Status",
            ],
            Brief(protectedChanges.Errors));
        Assert.Empty(protectedChanges.ValidRows);
    }

    [Fact]
    public async Task AShopifyProductAcceptsDescriptionTaxRateInventoryAndExistingScaleDiscounts()
    {
        SeedWithSizes(
            "Camiseta",
            source: "shopify",
            scaleOnFirst: TenPercentFromOne,
            variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true)]);

        var analysis = await AnalyzeAsync(
            Sheet(
            [
                Row(2, "CAM-S", "Camiseta", description: "Algodón peinado", taxRate: "IVA 19%", tracksInventory: "No", cop: "30000",
                    status: "Activo", discount: "12"),
                Row(3, "CAM-M", "Camiseta", description: "Algodón peinado", taxRate: "IVA 19%", tracksInventory: "No", cop: "32000",
                    status: "Activo"),
            ]),
            Iva19);

        Assert.Empty(analysis.Errors);
        var update = Assert.Single(analysis.Plan.Updates);
        Assert.True(update.IsChanged);
        Assert.Equal("Algodón peinado", update.Description);
        Assert.Equal(Iva19.Id, update.TaxRateId);
        Assert.False(update.TracksInventory);
        Assert.Equal(12m, Assert.Single(update.Variants[0].Pricing.Scales).Discount);
    }

    // ---- Estado ----

    [Fact]
    public async Task StatusFollowsTheProductWithoutOptionsAndEachVariantWithOptions()
    {
        // Sin opciones, «Estado» es el del producto.
        Seed("JAB-001", "Jabón", 5_000m, active: false);
        Seed("VEL-001", "Vela", 6_000m, active: true);

        // Con opciones, es el de cada variante y basta una activa para que el producto quede activo.
        SeedWithSizes("Camiseta", active: false, variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true)]);

        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "JAB-001", "Jabón", status: "Activo", cop: "5000"),
                Row(3, "VEL-001", "Vela", status: "Inactivo", cop: "6000"),
                Row(4, "CAM-S", "Camiseta", status: "Activo", cop: "30000"),
                Row(5, "CAM-M", "Camiseta", status: "Inactivo", cop: "32000"),
            ]));

        Assert.Empty(analysis.Errors);
        var byName = analysis.Plan.Updates.ToDictionary(update => update.Product.Name);

        Assert.True(byName["Jabón"].IsActiveAfter);
        Assert.True(byName["Jabón"].IsChanged);
        Assert.True(Assert.Single(byName["Jabón"].Variants).IsActive);

        Assert.False(byName["Vela"].IsActiveAfter);
        Assert.True(byName["Vela"].IsChanged);

        Assert.True(byName["Camiseta"].IsActiveAfter);
        Assert.Equal(
            [("CAM-S", true), ("CAM-M", false)],
            byName["Camiseta"].Variants.Select(variant => (variant.Code, variant.IsActive)).ToArray());
    }

    [Fact]
    public async Task AllInactiveRowsOfAnInactiveProductChangeNothing()
    {
        // Lo que la exportación escribe de un producto inactivo: «Inactivo» en todas sus filas, aunque sus variantes sigan activas.
        SeedWithSizes("Camiseta", active: false, variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true)]);

        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "CAM-S", "Camiseta", status: "Inactivo", cop: "30000"),
                Row(3, "CAM-M", "Camiseta", status: "Inactivo", cop: "32000"),
            ]));

        Assert.Empty(analysis.Errors);
        var update = Assert.Single(analysis.Plan.Updates);
        Assert.False(update.IsChanged);
        Assert.False(update.IsActiveAfter);
        Assert.All(update.Variants, variant => Assert.True(variant.IsActive));
    }

    [Fact]
    public async Task LeavingAProductWithOptionsWithoutAnyActiveVariantIsRejectedByTheDomainRule()
    {
        SeedWithSizes("Camiseta", variants: [("CAM-S", "S", 30_000m, true), ("CAM-M", "M", 32_000m, true)]);

        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "CAM-S", "Camiseta", status: "Inactivo", cop: "30000"),
                Row(3, "CAM-M", "Camiseta", status: "Inactivo", cop: "32000"),
            ]));

        // La regla es del producto entero, no de una fila: las dos quedan marcadas y ninguna entra al plan.
        Assert.Equal(["2:invalid:", "3:invalid:"], Brief(analysis.Errors));
        Assert.All(analysis.Errors, error => Assert.Contains("catalog.variant.active_required", error.Message));
        Assert.Empty(analysis.ValidRows);
        Assert.Empty(analysis.Plan.Updates);
    }

    // ---- Avisos ----

    [Fact]
    public async Task WarnsWhenAServiceIsMarkedAsTrackingInventory()
    {
        Seed("SER-001", "Instalación", 80_000m, kind: ProductKind.Service);

        var analysis = await AnalyzeAsync(Sheet(
            [
                Row(2, "SER-001", "Instalación", tracksInventory: "Sí", cop: "80000"),
                Row(3, "NEW-001", "Vela", tracksInventory: "Sí", cop: "1000"),
            ]));

        Assert.Empty(analysis.Errors);
        Assert.Equal(2, analysis.ValidRows.Count);
        Assert.Equal(["2:inventory_ignored_for_service:TracksInventory"], Brief(analysis.Warnings));
    }

    [Fact]
    public async Task AWarningOfARowThatEndedWithAnErrorIsNotListed()
    {
        Seed("SER-001", "Instalación", 80_000m, kind: ProductKind.Service);

        var analysis = await AnalyzeAsync(Sheet([Row(2, "SER-001", "Instalación", tracksInventory: "Sí", cop: "abc")]));

        Assert.Equal(["2:price_invalid:Prices.COP"], Brief(analysis.Errors));
        Assert.Empty(analysis.Warnings);
    }
}
