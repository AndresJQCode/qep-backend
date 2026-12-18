using BuildingBlocks.Application;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using static Modules.Catalog.UnitTests.ImportSheets;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// Los tres casos de uso de la importación de productos (tarjeta 549): la plantilla, la vista previa que no escribe nada y la
/// confirmación todo o nada, que escribe en un solo guardado. Los dobles son los del borde: el lector del Excel, el reloj, la unidad de
/// trabajo y la auditoría.
/// </summary>
public sealed class ImportProductsHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ReceivedAt = Now.AddHours(1);

    private static readonly TaxRate Iva19 = TaxRate.Create(TaxRateId.New(), TenantId, "IVA 19%", 19, "IVA", "CO", null, null, Now);

    private readonly FakeProductRepository _products = new();
    private readonly ImportUnitOfWork _unitOfWork = new();
    private readonly ImportAuditPublisher _audit = new();

    private ProductImportAnalyzer Analyzer(ScriptedProductImporter importer) =>
        new(
            importer,
            new ExcelProductRowRules(),
            _products,
            new ImportTaxRateRepository(Iva19),
            new ImportOptionRepository(),
            new ImportClock(ReceivedAt));

    private static ImportExecutionContext Context(bool permitted = true, Guid? tenantId = null) =>
        new(tenantId ?? TenantId, ActorId, permitted);

    private ImportProductsHandler Import(ExcelProductSheet sheet, ImportExecutionContext? context = null) =>
        new(context ?? Context(), Analyzer(new ScriptedProductImporter(sheet)), _products, _unitOfWork, _audit);

    private PreviewProductImportHandler Preview(ExcelProductSheet sheet, ImportExecutionContext? context = null) =>
        new(context ?? Context(), Analyzer(new ScriptedProductImporter(sheet)));

    private static ImportProductsCommand ImportCommand() => new(TenantId, new ProductImportFile("productos.xlsx", 2048, Stream.Null));

    private static PreviewProductImportCommand PreviewCommand() => new(TenantId, new ProductImportFile("productos.xlsx", 2048, Stream.Null));

    private Product Seed(string code, string name, decimal cop, bool active = true)
    {
        var product = Product.Create(
            ProductId.New(),
            TenantId,
            name,
            ProductDetails.Empty,
            new ProductVariantInput
            {
                Code = code,
                Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = cop } },
            },
            [],
            Now);
        if (!active)
        {
            product.Deactivate(Now);
        }

        _products.Seed(product);
        return product;
    }

    private static string[] Actions(ImportAuditPublisher audit) => audit.Published.Select(entry => entry.Action).ToArray();

    // ---- Confirmación ----

    [Fact]
    public async Task AnyRowErrorAnswersRowsInvalidAndSavesNothing()
    {
        var seeded = Seed("VEL-001", "Vela", 45_000m);
        var version = seeded.Version;

        // Una fila válida (un cambio de precio y un alta) y una con error: ninguna se importa.
        var sheet = Sheet(
        [
            Row(2, "VEL-001", "Vela", cop: "50000"),
            Row(3, "NEW-001", "Jabón", cop: "2000"),
            Row(4, "NEW-002", name: null, cop: "3000"),
        ]);

        var exception = await Assert.ThrowsAsync<CatalogDomainException>(() => Import(sheet).HandleAsync(ImportCommand(), CancellationToken.None));

        Assert.Equal("catalog.import.rows_invalid", exception.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_products.Added);
        Assert.Empty(_products.PriceChanges);
        Assert.Empty(_audit.Published);
        Assert.Equal(version, seeded.Version);
        Assert.Equal(45_000m, seeded.Variants.Single().PriceIn("COP"));
    }

    [Fact]
    public async Task ALongFileNameIsBoundedInTheAuditResourceIdAndAShortOneIsKept()
    {
        var longName = new string('a', 296) + ".xlsx";

        await Import(Sheet([Row(2, "NEW-001", "Jabón", cop: "2000")]))
            .HandleAsync(new ImportProductsCommand(TenantId, new ProductImportFile(longName, 2048, Stream.Null)), CancellationToken.None);
        await Import(Sheet([Row(2, "NEW-002", "Vela", cop: "2000")]))
            .HandleAsync(ImportCommand(), CancellationToken.None);

        var summaries = _audit.Published.Where(entry => entry.Action == "catalog.product.imported").ToList();
        Assert.Equal(2, summaries.Count);
        Assert.InRange(summaries[0].ResourceId.Length, 1, 150);
        Assert.StartsWith("aaaa", summaries[0].ResourceId);
        Assert.Equal("productos.xlsx", summaries[1].ResourceId);
    }

    [Fact]
    public async Task AValidFileCreatesUpdatesRecordsPriceHistoryAndAudits()
    {
        var seeded = Seed("VEL-001", "Vela", 45_000m);
        var version = seeded.Version;

        var result = await Import(Sheet(
            [
                Row(2, "VEL-001", "Vela", cop: "50000"),
                Row(3, "NEW-001", "Jabón de avena", cop: "2000", usd: "0.5"),
            ]))
            .HandleAsync(ImportCommand(), CancellationToken.None);

        // Un solo guardado para todo el archivo.
        Assert.Equal(1, _unitOfWork.Saves);

        var created = Assert.Single(_products.Added);
        Assert.Equal("Jabón de avena", created.Name);
        Assert.Equal("NEW-001", created.Variants.Single().Code);
        Assert.Equal(2_000m, created.Variants.Single().PriceIn("COP"));
        Assert.Equal(0.5m, created.Variants.Single().PriceIn("USD"));
        Assert.True(created.IsActive);

        Assert.Equal(50_000m, seeded.Variants.Single().PriceIn("COP"));
        Assert.Equal(version + 1, seeded.Version);
        var change = Assert.Single(_products.PriceChanges);
        Assert.Equal(seeded.Id, change.ProductId);
        Assert.Equal("COP", change.Currency);
        Assert.Equal(45_000m, change.PreviousValue);
        Assert.Equal(50_000m, change.NewValue);
        Assert.Equal(ActorId, change.ChangedBy);

        Assert.Equal(
            ["catalog.product.created", "catalog.product.updated", "catalog.product.imported"],
            Actions(_audit));
        Assert.Equal(created.Id.ToString(), _audit.Published[0].ResourceId);
        Assert.Equal(seeded.Id.ToString(), _audit.Published[1].ResourceId);
        Assert.All(_audit.Published, entry => Assert.Equal(TenantId, entry.TenantId));
        Assert.All(_audit.Published, entry => Assert.Equal(ActorId, entry.ActorId));
        Assert.Equal(("productos.xlsx", "success:2"), (_audit.Published[2].ResourceId, _audit.Published[2].Outcome));

        // Todo o nada: un 200 siempre dice que entró todo y que no hubo errores.
        Assert.Equal(
            ("productos.xlsx", ReceivedAt, 2, 2, 0),
            (result.FileName, result.ReceivedAt, result.TotalRows, result.ImportedCount, result.ErrorCount));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task AnInactiveProductIsActivatedUpdatedAndLeftAsTheFileSays()
    {
        var staysInactive = Seed("JAB-001", "Jabón", 5_000m, active: false);
        var becomesActive = Seed("VEL-001", "Vela", 6_000m, active: false);
        var becomesInactive = Seed("ACE-001", "Aceite", 7_000m);

        await Import(Sheet(
            [
                Row(2, "JAB-001", "Jabón", status: "Inactivo", cop: "5500"),
                Row(3, "VEL-001", "Vela", status: "Activo", cop: "6500"),
                Row(4, "ACE-001", "Aceite", status: "Inactivo", cop: "7500"),
                Row(5, "NEW-001", "Velón", status: "Inactivo", cop: "100"),
            ]))
            .HandleAsync(ImportCommand(), CancellationToken.None);

        // El precio nuevo entró en los tres, aunque Update exija un producto activo: se activa, se actualiza y se deja como dice el archivo.
        Assert.Equal(5_500m, staysInactive.Variants.Single().PriceIn("COP"));
        Assert.False(staysInactive.IsActive);
        Assert.Equal(6_500m, becomesActive.Variants.Single().PriceIn("COP"));
        Assert.True(becomesActive.IsActive);
        Assert.Equal(7_500m, becomesInactive.Variants.Single().PriceIn("COP"));
        Assert.False(becomesInactive.IsActive);
        Assert.False(Assert.Single(_products.Added).IsActive);

        // Un cambio de estado se audita; un producto que termina como empezó no.
        Assert.Equal(
            [
                "catalog.product.created", "catalog.product.deactivated",
                "catalog.product.updated", "catalog.product.updated", "catalog.product.activated",
                "catalog.product.updated", "catalog.product.deactivated",
                "catalog.product.imported",
            ],
            Actions(_audit));
    }

    [Fact]
    public async Task AReuploadedExportChangesNothingAndLeavesNoTrace()
    {
        var seeded = Seed("VEL-001", "Vela", 45_000m);
        var inactive = Seed("JAB-001", "Jabón", 5_000m, active: false);
        var versions = (seeded.Version, inactive.Version);

        await Import(Sheet(
            [
                Row(2, "VEL-001", "Vela", status: "Activo", tracksInventory: "Sí", cop: "45000"),
                Row(3, "JAB-001", "Jabón", status: "Inactivo", tracksInventory: "Sí", cop: "5000"),
            ]))
            .HandleAsync(ImportCommand(), CancellationToken.None);

        Assert.Equal(versions, (seeded.Version, inactive.Version));
        Assert.Empty(_products.PriceChanges);
        Assert.Empty(_products.Added);
        Assert.Equal(["catalog.product.imported"], Actions(_audit));
        Assert.Equal(1, _unitOfWork.Saves);
    }

    // ---- Vista previa ----

    [Fact]
    public async Task PreviewListsTheValidRowsTheErrorsAndTheSummaryWithoutWritingAnything()
    {
        var seeded = Seed("VEL-001", "Vela", 45_000m);
        var version = seeded.Version;

        var preview = await Preview(Sheet(
            [
                Row(2, "VEL-001", "Vela", variant: "Grande", cop: "50000"),
                Row(3, "NEW-001", "Jabón", cop: "2000"),
                Row(4, "NEW-002", name: null, cop: "3000"),
            ]))
            .HandleAsync(PreviewCommand(), CancellationToken.None);

        Assert.Equal("productos.xlsx", preview.FileName);
        Assert.Equal(3, preview.TotalRows);
        Assert.Equal(
            [
                new ProductImportRowPreviewDto(2, new ProductImportRowProductDto("Vela", "VEL-001", "update"), "Grande"),
                new ProductImportRowPreviewDto(3, new ProductImportRowProductDto("Jabón", "NEW-001", "create"), null),
            ],
            preview.ValidRows);
        var error = Assert.Single(preview.Errors);
        Assert.Equal((4, "catalog.import.row.name_required", "Name"), (error.RowNumber, error.Code, error.Field));
        Assert.Empty(preview.Warnings);
        Assert.Equal(new ProductImportSummaryDto(ProductsToCreate: 1, ProductsToUpdate: 1, Variants: 2), preview.Summary);

        // No escribe nada.
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_products.Added);
        Assert.Empty(_products.PriceChanges);
        Assert.Empty(_audit.Published);
        Assert.Equal(version, seeded.Version);
        Assert.Equal(45_000m, seeded.Variants.Single().PriceIn("COP"));
    }

    // ---- Autorización ----

    [Fact]
    public async Task AnotherTenantOrAMissingPermissionIsForbiddenBeforeReadingTheFile()
    {
        var importer = new ScriptedProductImporter(Sheet([Row(2, "A-1", cop: "1")]));
        var analyzer = Analyzer(importer);
        var template = new ImportTemplateBuilder();

        foreach (var context in new[] { Context(permitted: false), Context(tenantId: Guid.CreateVersion7()) })
        {
            var handlers = new Func<Task>[]
            {
                () => new GetProductImportTemplateHandler(
                    context, new ImportCurrencies(["COP"]), new ImportDefaultCurrency("COP"), new ImportTaxRateRepository(Iva19), template)
                    .HandleAsync(new GetProductImportTemplateQuery(TenantId), CancellationToken.None),
                () => new PreviewProductImportHandler(context, analyzer).HandleAsync(PreviewCommand(), CancellationToken.None),
                () => new ImportProductsHandler(context, analyzer, _products, _unitOfWork, _audit)
                    .HandleAsync(ImportCommand(), CancellationToken.None),
            };

            foreach (var handler in handlers)
            {
                var exception = await Assert.ThrowsAsync<RequestForbiddenException>(handler);
                Assert.Equal("authorization.denied", exception.Code);
            }
        }

        Assert.Equal(0, importer.Reads);
        Assert.Equal(0, template.Builds);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Published);
    }

    // ---- Plantilla ----

    [Fact]
    public async Task TheTemplateHasTheCurrenciesInUseAndTheDefaultAndOnlyTheActiveVatRates()
    {
        var iva5 = TaxRate.Create(TaxRateId.New(), TenantId, "IVA 5%", 5, "IVA", "CO", null, null, Now);
        var oldIva = TaxRate.Create(TaxRateId.New(), TenantId, "IVA 16%", 16, "IVA", "CO", null, null, Now);
        oldIva.Deactivate(Now);
        var retefuente = TaxRate.Create(TaxRateId.New(), TenantId, "Retefuente 2.5%", 2.5m, "Retefuente", "CO", null, null, Now);
        var template = new ImportTemplateBuilder();

        var file = await new GetProductImportTemplateHandler(
                Context(),
                new ImportCurrencies(["USD", "EUR"]),
                new ImportDefaultCurrency("COP"),
                new ImportTaxRateRepository(Iva19, iva5, oldIva, retefuente),
                template)
            .HandleAsync(new GetProductImportTemplateQuery(TenantId), CancellationToken.None);

        Assert.Equal("plantilla-productos.xlsx", file.FileName);
        Assert.Equal(new byte[] { 1, 2, 3 }, file.Content);
        // En el orden del catálogo de monedas (COP, USD, EUR), sin repetir la que ya estaba en uso.
        Assert.Equal(["COP", "USD", "EUR"], template.Currencies);
        Assert.Equal(["IVA 19%", "IVA 5%"], template.TaxRateNames);
    }

    [Fact]
    public async Task TheDefaultCurrencyIsNotRepeatedWhenItIsAlreadyInUse()
    {
        var template = new ImportTemplateBuilder();

        await new GetProductImportTemplateHandler(
                Context(), new ImportCurrencies(["COP", "USD"]), new ImportDefaultCurrency("COP"), new ImportTaxRateRepository(), template)
            .HandleAsync(new GetProductImportTemplateQuery(TenantId), CancellationToken.None);

        Assert.Equal(["COP", "USD"], template.Currencies);
        Assert.Empty(template.TaxRateNames);
    }
}
