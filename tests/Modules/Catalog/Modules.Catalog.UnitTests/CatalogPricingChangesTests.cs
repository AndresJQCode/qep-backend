using System.Text.Json;
using Modules.Catalog.Domain;
using Modules.Catalog.Infrastructure.Persistence;

namespace Modules.Catalog.UnitTests;

/// <summary>Spec 903 §2.2 y §3.1: qué cambios del catálogo publican <c>catalog.pricing.changed.v1</c> y con qué cuerpo. El
/// contexto no abre conexión: basta lo que el ChangeTracker tiene por guardar.</summary>
public sealed class CatalogPricingChangesTests : IDisposable
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly CatalogDbContext _context = new CatalogDbContextFactory().CreateDbContext([]);

    public void Dispose() => _context.Dispose();

    [Fact]
    public void ChangingAPricePublishesTheVariant()
    {
        var product = Attached(NewProduct());

        Update(product, pricing => pricing with { Prices = Cop(21_000m) });

        var message = Assert.Single(Collect());
        Assert.Equal("catalog.pricing.changed.v1", message.EventName);
        Assert.Equal(TenantId.ToString(), message.CorrelationId);
        Assert.Equal(Now, message.OccurredAt);
        using var payload = JsonDocument.Parse(message.PayloadJson);
        Assert.Equal(["tenantId", "variantIds"], payload.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(TenantId, payload.RootElement.GetProperty("tenantId").GetGuid());
        Assert.Equal(VariantIds(product), Ids(payload.RootElement));
    }

    [Fact]
    public void AddingOrRemovingACurrencyPublishesTheVariant()
    {
        var product = Attached(NewProduct());

        Update(product, pricing => pricing with
        {
            Prices = new Dictionary<string, decimal> { ["COP"] = 20_000m, ["USD"] = 5m },
        });
        AssertVariants(VariantIds(product));

        _context.ChangeTracker.AcceptAllChanges();
        Update(product, pricing => pricing with { Prices = Cop(20_000m) });
        AssertVariants(VariantIds(product));
    }

    [Fact]
    public void RecreatingTheSameScalesPublishesNothing()
    {
        var product = Attached(NewProduct());

        Update(product, pricing => pricing);

        Assert.Empty(Collect());
    }

    [Theory]
    [InlineData("FromUnit")]
    [InlineData("ToUnit")]
    [InlineData("Discount")]
    [InlineData("Restriction")]
    [InlineData("Multiple")]
    [InlineData("AllowGrouping")]
    public void ChangingAScalePublishesTheVariant(string changed)
    {
        var product = Attached(NewProduct());
        var scale = changed switch
        {
            "FromUnit" => Scale with { FromUnit = 11 },
            "ToUnit" => Scale with { ToUnit = 50 },
            "Discount" => Scale with { Discount = 6m },
            "Restriction" => Scale with { Restriction = PriceScaleRestriction.PackagingUnit, Multiple = null },
            "Multiple" => Scale with { Multiple = 7 },
            _ => Scale with { AllowGrouping = true },
        };

        Update(product, pricing => pricing with { Scales = [scale] });

        AssertVariants(VariantIds(product));
    }

    [Fact]
    public void ChangingThePackagingUnitsPublishesTheVariant()
    {
        var product = Attached(NewProduct());

        Update(product, pricing => pricing with { PackagingUnits = [24] });

        AssertVariants(VariantIds(product));
    }

    [Fact]
    public void AssigningAnotherTaxRatePublishesEveryVariant()
    {
        var product = Attached(NewProduct(variants: 3, taxRate: TaxRateId.New()));

        Update(product, details: new ProductDetails { TaxRateId = TaxRateId.New() });

        AssertVariants(VariantIds(product));
    }

    [Fact]
    public void RemovingTheTaxRatePublishesEveryVariant()
    {
        var product = Attached(NewProduct(variants: 3, taxRate: TaxRateId.New()));

        Update(product, details: ProductDetails.Empty);

        AssertVariants(VariantIds(product));
    }

    [Fact]
    public void ReactivatingPublishes()
    {
        var product = NewProduct(variants: 2);
        product.Deactivate(Now);
        Attached(product);

        product.Activate(Now);

        AssertVariants(VariantIds(product));
    }

    [Fact]
    public void ReactivatingAVariantPublishesIt()
    {
        var product = NewProduct(variants: 2);
        var variant = product.Variants[1].Id;
        Update(product, active: id => id != variant);
        Attached(product);

        Update(product, active: _ => true);

        AssertVariants([variant.Value]);
    }

    [Fact]
    public void DeactivatingPublishesNothing()
    {
        var product = Attached(NewProduct(variants: 2));
        var variant = product.Variants[1].Id;

        Update(product, active: id => id != variant);
        Assert.Empty(Collect());

        product.Deactivate(Now);
        Assert.Empty(Collect());
    }

    [Fact]
    public void ActivatingAndDeactivatingInTheSameSavePublishesNothing()
    {
        var product = NewProduct();
        product.Deactivate(Now);
        Attached(product);

        product.Activate(Now);
        Update(product, pricing => pricing);
        product.Deactivate(Now);

        Assert.Empty(Collect());
    }

    [Fact]
    public void ChangingAnOverridePublishesTheVariant()
    {
        var variantId = VariantId.New();
        var priceListId = PriceListId.New();
        var item = PriceListOverride.Create(TenantId, priceListId, variantId, "COP", 10_000m);
        _context.Attach(item);

        item.ChangeAmount(11_000m);
        AssertVariants([variantId.Value]);

        _context.ChangeTracker.AcceptAllChanges();
        _context.Remove(item);
        AssertVariants([variantId.Value]);

        _context.ChangeTracker.Clear();
        _context.Add(PriceListOverride.Create(TenantId, priceListId, variantId, "COP", 10_000m));
        AssertVariants([variantId.Value]);
    }

    [Fact]
    public void ChangingARatePercentagePublishesTheTenant()
    {
        var rate = NewTaxRate();
        _context.Attach(rate);

        rate.Update(rate.Name, 5m, rate.MinimumBase, Now);

        AssertTenant();
    }

    // Una retención no va en las líneas: la elige el cliente o la empresa, y la sigue el spec 901.
    [Fact]
    public void ChangingAWithholdingPercentagePublishesNothing()
    {
        var rate = TaxRate.Create(TaxRateId.New(), TenantId, "Retefuente 2.5%", 2.5m, "Retefuente", "CO", null, null, Now);
        _context.Attach(rate);

        rate.Update(rate.Name, 3.5m, rate.MinimumBase, Now);

        Assert.Empty(Collect());
    }

    [Fact]
    public void ChangingAListAdjustmentPublishesTheTenant()
    {
        var list = PriceList.Create(TenantId, "Mayorista", -10m, PriceListVisibility.AllActive, [], Now);
        _context.Attach(list);

        list.Update(list.Name, -15m, PriceListVisibility.AllActive, [], Now, showPrices: true);

        AssertTenant();
    }

    [Fact]
    public void ChangingTheQuotationsChannelPublishesTheTenant()
    {
        var channel = ChannelPriceList.Assign(TenantId, PriceChannel.Quotations, PriceListId.New());
        _context.Attach(channel);

        channel.Reassign(PriceListId.New());
        AssertTenant();

        _context.ChangeTracker.AcceptAllChanges();
        _context.Remove(channel);
        AssertTenant();

        _context.ChangeTracker.Clear();
        _context.Add(ChannelPriceList.Assign(TenantId, PriceChannel.Quotations, PriceListId.New()));
        AssertTenant();
    }

    [Fact]
    public void ChangingAnotherChannelPublishesNothing()
    {
        var channel = ChannelPriceList.Assign(TenantId, PriceChannel.Pos, PriceListId.New());
        _context.Attach(channel);

        channel.Reassign(PriceListId.New());
        Assert.Empty(Collect());

        _context.ChangeTracker.AcceptAllChanges();
        _context.Add(ChannelPriceList.Assign(TenantId, PriceChannel.Store, PriceListId.New()));
        Assert.Empty(Collect());
    }

    [Fact]
    public void ATenantChangeReplacesTheVariantOnes()
    {
        var product = Attached(NewProduct());
        var rate = NewTaxRate();
        _context.Attach(rate);

        Update(product, pricing => pricing with { Prices = Cop(21_000m) });
        rate.Update(rate.Name, 5m, rate.MinimumBase, Now);

        AssertTenant();
    }

    [Fact]
    public void ANewProductPublishesNothing()
    {
        _context.Add(NewProduct(variants: 2, taxRate: TaxRateId.New()));

        Assert.Empty(Collect());
    }

    [Fact]
    public void RenamingPublishesNothing()
    {
        var product = Attached(NewProduct());

        Update(product, pricing => pricing, name: "Otro nombre");

        Assert.Empty(Collect());
    }

    [Fact]
    public void ChangingTheCostPublishesNothing()
    {
        var product = Attached(NewProduct());

        Update(product, costs: new Dictionary<string, decimal> { ["COP"] = 8_000m });

        Assert.Empty(Collect());
    }

    [Fact]
    public void SplitsTheVariantsInMessagesOf500()
    {
        var product = Attached(NewProduct(variants: 501));

        Update(product, details: new ProductDetails { TaxRateId = TaxRateId.New() });

        var batches = Collect().Select(message => Ids(JsonDocument.Parse(message.PayloadJson).RootElement)).ToList();
        Assert.Equal([500, 1], batches.Select(batch => batch.Count));
        Assert.Equal(VariantIds(product), batches.SelectMany(batch => batch));
    }

    private static readonly PriceScaleInput Scale = new(10, 49, 5m, PriceScaleRestriction.Multiple, 6);

    private static Dictionary<string, decimal> Cop(decimal amount) => new() { ["COP"] = amount };

    private static Product NewProduct(int variants = 1, TaxRateId? taxRate = null)
    {
        var inputs = Enumerable.Range(0, variants)
            .Select(index => new ProductVariantInput
            {
                Code = $"V-{index:0000}",
                OptionValueIds = variants == 1 ? [] : [Guid.CreateVersion7()],
                Pricing = new ProductPricing { Prices = Cop(20_000m), Scales = [Scale], PackagingUnits = [12] },
            })
            .ToList();

        return Product.Create(
            ProductId.New(),
            TenantId,
            "Vela de soja",
            new ProductDetails { TaxRateId = taxRate },
            variants == 1 ? [] : [Guid.CreateVersion7()],
            inputs,
            [],
            Now);
    }

    private static TaxRate NewTaxRate() =>
        TaxRate.Create(TaxRateId.New(), TenantId, "IVA general", 19m, "IVA", "CO", null, null, Now);

    private Product Attached(Product product)
    {
        _context.Attach(product);
        return product;
    }

    // Como el PUT: reemplaza el recurso entero con lo guardado, salvo lo que la prueba cambia.
    private static void Update(
        Product product,
        Func<ProductPricing, ProductPricing>? pricing = null,
        ProductDetails? details = null,
        Func<VariantId, bool>? active = null,
        IReadOnlyDictionary<string, decimal>? costs = null,
        string? name = null)
    {
        var inputs = product.Variants
            .Select(variant =>
            {
                var saved = new ProductPricing
                {
                    Prices = variant.Prices.ToDictionary(price => price.Currency, price => price.Amount),
                    Scales = variant.PriceScales
                        .Select(scale => new PriceScaleInput(
                            scale.FromUnit,
                            scale.ToUnit,
                            scale.Discount,
                            scale.Restriction,
                            scale.Multiple,
                            scale.AllowGrouping))
                        .ToList(),
                    PackagingUnits = variant.PackagingUnits.ToArray(),
                };
                return new ProductVariantInput
                {
                    Id = variant.Id.Value,
                    Code = variant.Code,
                    OptionValueIds = variant.OptionValueIds,
                    Pricing = pricing?.Invoke(saved) ?? saved,
                    IsActive = active?.Invoke(variant.Id) ?? variant.IsActive,
                    Costs = costs,
                };
            })
            .ToList();

        product.Update(
            name ?? product.Name,
            details ?? new ProductDetails { TaxRateId = product.TaxRateId },
            product.OptionIds,
            inputs,
            [],
            Now);
    }

    private IReadOnlyList<CatalogOutboxMessage> Collect() => CatalogPricingChanges.Collect(_context.ChangeTracker, Now);

    private static List<Guid> VariantIds(Product product) => product.Variants.Select(variant => variant.Id.Value).Order().ToList();

    private static List<Guid> Ids(JsonElement payload) =>
        payload.GetProperty("variantIds").EnumerateArray().Select(id => id.GetGuid()).ToList();

    private void AssertVariants(IReadOnlyList<Guid> expected)
    {
        using var payload = JsonDocument.Parse(Assert.Single(Collect()).PayloadJson);
        Assert.Equal(expected, Ids(payload.RootElement));
    }

    private void AssertTenant()
    {
        using var payload = JsonDocument.Parse(Assert.Single(Collect()).PayloadJson);
        Assert.Equal(TenantId, payload.RootElement.GetProperty("tenantId").GetGuid());
        Assert.Equal(JsonValueKind.Null, payload.RootElement.GetProperty("variantIds").ValueKind);
    }
}
