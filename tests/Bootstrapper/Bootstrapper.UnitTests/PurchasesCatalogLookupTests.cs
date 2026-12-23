using Microsoft.EntityFrameworkCore;
using Modules.Catalog.Domain;
using Modules.Catalog.Infrastructure.Persistence;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Catalog → Purchases. El nombre de la línea se congela en <c>name varchar(300)</c>, y el nombre visible de una variante
/// («{producto} – {v1} / {v2} / {v3}») llega a 389 caracteres: se recorta aquí, en el único camino que usan la vista previa,
/// el alta y la edición, para que los tres respondan lo mismo.
/// </summary>
public sealed class PurchasesCatalogLookupTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] Letters = ["A", "B", "C"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALongVariantNameIsFittedTo300AndIsTheSameOnEveryCall()
    {
        var options = Letters
            .Select(letter => OptionDefinition.Create(TenantId, "Opción " + letter, [new string(letter[0], 60)], isActive: true, Now))
            .ToArray();
        var product = Product.Create(
            ProductId.New(),
            TenantId,
            new string('P', 200),
            new ProductDetails(),
            [.. options.Select(option => option.Id.Value)],
            [
                new ProductVariantInput
                {
                    Code = "LARGO-1",
                    OptionValueIds = [.. options.Select(option => option.Values.Single().Id)],
                    Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = 1_000m } },
                },
            ],
            [],
            Now);
        var variantId = product.Variants.Single().Id.Value;
        var lookup = LookupOf(product, options);

        var first = (await lookup.FindVariantsAsync(TenantId, [variantId], Ct))[variantId].Name;
        var second = (await lookup.FindVariantsAsync(TenantId, [variantId], Ct))[variantId].Name;

        Assert.Equal(300, first.Length);
        Assert.EndsWith("…", first);
        Assert.Equal(first, second);
    }

    // Tarjeta 611: el stock propio sólo se muestra a quien maneja inventario, así que la referencia lo dice.
    [Fact]
    public async Task TheRefSaysWhetherTheProductTracksInventory()
    {
        var tracked = ProductWith("TRACKED-1", tracksInventory: true);
        var untracked = ProductWith("UNTRACKED-1", tracksInventory: false);
        var lookup = LookupOf(tracked, untracked);

        var refs = await lookup.FindVariantsAsync(
            TenantId, [tracked.Variants.Single().Id.Value, untracked.Variants.Single().Id.Value], Ct);

        Assert.True(refs[tracked.Variants.Single().Id.Value].TracksInventory);
        Assert.False(refs[untracked.Variants.Single().Id.Value].TracksInventory);
    }

    // El índice único de Catalog distingue mayúsculas: «abc» y «ABC» son dos variantes distintas y se encuentra la exacta.
    [Fact]
    public async Task FindingByCodeIsExact()
    {
        var lower = ProductWith("abc", tracksInventory: true);
        var upper = ProductWith("ABC", tracksInventory: true);
        var lookup = LookupOf(lower, upper);

        var found = await lookup.FindVariantByCodeAsync(TenantId, "ABC", Ct);

        Assert.Equal(upper.Variants.Single().Id.Value, found?.VariantId);
        Assert.Null(await lookup.FindVariantByCodeAsync(TenantId, "abd", Ct));
    }

    // Sólo el SQL de FindExistingCodesAsync toca el contexto; la prueba de punta a punta lo ejerce contra el esquema migrado.
    private static PurchasesCatalogLookup LookupOf(Product product, OptionDefinition[] options) =>
        new(
            new FakeProductRepository(product),
            new FakeOptionDefinitionRepository(options),
            new FakeTaxRateRepository(),
            new FakeProductImageLookup(),
            UnusedCatalog());

    private static PurchasesCatalogLookup LookupOf(params Product[] products) =>
        new(
            new FakeProductRepository(products),
            new FakeOptionDefinitionRepository(),
            new FakeTaxRateRepository(),
            new FakeProductImageLookup(),
            UnusedCatalog());

    private static CatalogDbContext UnusedCatalog() =>
        new(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql("Host=localhost;Database=unused").Options);

    private static Product ProductWith(string code, bool tracksInventory) =>
        Product.Create(
            ProductId.New(),
            TenantId,
            "Producto " + code,
            new ProductDetails(),
            [],
            [
                new ProductVariantInput
                {
                    Code = code,
                    Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = 1_000m } },
                },
            ],
            [],
            Now,
            tracksInventory: tracksInventory);
}
