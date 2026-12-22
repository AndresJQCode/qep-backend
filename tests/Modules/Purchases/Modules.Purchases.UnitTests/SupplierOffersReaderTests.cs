using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 617, CA-1 y CA-2: las ofertas de una variante propia, una por proveedor. El preferido va primero y los demás por costo
/// ascendente; los que no tienen precio o usan otra moneda que la del tenant, al final y sin convertir. Todo costo es sin IVA.
/// </summary>
public sealed class SupplierOffersReaderTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeWholesaleCatalog _wholesale = new() { Currency = "COP" };
    private readonly FakeSupplierProductRepository _links = new();
    private readonly Guid _variantId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SupplierOffersReader Reader(string tenantCurrency = "COP") =>
        new(_links, _suppliers, new SupplierProductCostReader(_wholesale), new FakeTenantDefaultCurrency(tenantCurrency));

    private Guid AddExternal(string name, decimal? cost, string currency = "COP", bool preferred = false, Guid? supplierId = null)
    {
        var id = supplierId ?? Guid.CreateVersion7();
        _suppliers.Add(id, name);
        var link = _links.Seed(SupplierProduct.ForExternal(TenantId, id, _variantId, "X-" + name, SupplierCost.From(cost ?? 1m, currency), Now));
        if (preferred)
        {
            link.SetPreferred(true, Now);
        }

        return id;
    }

    private (Guid SupplierId, SupplierProduct Link) AddWholesaler(
        string name, decimal listPrice = 11900m, decimal taxRate = 19m, bool preferred = false, Guid? supplierId = null)
    {
        var id = supplierId ?? Guid.CreateVersion7();
        if (!_suppliers.Suppliers.ContainsKey(id))
        {
            _suppliers.Add(id, name, linkedTenantId: Guid.CreateVersion7());
        }

        var item = _wholesale.Add("W-" + name, listPrice + 2000m, 0m, listPrice, taxRate);
        var link = _links.Seed(SupplierProduct.LinkedTo(TenantId, id, item.VariantId, "W-" + name, _variantId, Now));
        if (preferred)
        {
            link.SetPreferred(true, Now);
        }

        return (id, link);
    }

    private async Task<IReadOnlyList<SupplierOffer>> ListAsync(string tenantCurrency = "COP") =>
        await Reader(tenantCurrency).ListAsync(TenantId, _variantId, Ct);

    [Fact]
    public async Task ThePreferredGoesFirstAndTheRestByCost()
    {
        var cheap = AddExternal("Barato", 6000m);
        var preferred = AddExternal("Preferido", 12500m, preferred: true);
        var middle = AddExternal("Medio", 9000m);

        var offers = await ListAsync();

        Assert.Equal([preferred, cheap, middle], offers.Select(offer => offer.Supplier.Id));
        Assert.Equal([12500m, 6000m, 9000m], offers.Select(offer => offer.Cost?.UnitCost));
        Assert.Equal([true, false, false], offers.Select(offer => offer.IsPreferred));
    }

    [Fact]
    public async Task OtherCurrenciesAndNoPriceGoLast()
    {
        // La moneda del tenant es COP: 5 USD no se convierte ni se compara con 9000 COP, y por eso va después aunque sea «menos».
        var noPrice = AddWholesaler("Mayorista sin precio").SupplierId;
        _wholesale.HiddenVariants.UnionWith(_wholesale.Items.Keys);
        var dollars = AddExternal("En dolares", 5m, "USD");
        var pesos = AddExternal("En pesos", 9000m);

        var offers = await ListAsync();

        Assert.Equal([pesos, dollars, noPrice], offers.Select(offer => offer.Supplier.Id));
        Assert.Equal([(decimal?)9000m, 5m, null], offers.Select(offer => offer.Cost?.UnitCost));
        Assert.Equal(["COP", "USD", null], offers.Select(offer => offer.Cost?.Currency));
    }

    [Fact]
    public async Task ThePreferredWithoutPriceStillGoesFirst()
    {
        var preferred = AddWholesaler("Mayorista preferido", preferred: true).SupplierId;
        _wholesale.HiddenVariants.UnionWith(_wholesale.Items.Keys);
        var priced = AddExternal("Con precio", 9000m);

        var offers = await ListAsync();

        Assert.Equal([preferred, priced], offers.Select(offer => offer.Supplier.Id));
        Assert.Null(offers[0].Cost?.UnitCost);
    }

    [Fact]
    public async Task AWholesalerCostIsNetOfVat()
    {
        AddWholesaler("Mayorista", listPrice: 11900m, taxRate: 19m);

        var offer = Assert.Single(await ListAsync());

        Assert.Equal((10000m, "COP"), (offer.Cost?.UnitCost, offer.Cost?.Currency));
        Assert.True(offer.Supplier.LinkedTenantId is not null);
    }

    [Fact]
    public async Task ASupplierWithTwoLinksIsOneOffer()
    {
        var (supplierId, expensive) = AddWholesaler("Doble", listPrice: 23800m);
        var (_, cheap) = AddWholesaler("Doble", listPrice: 5950m, supplierId: supplierId);

        var withoutPreferred = Assert.Single(await ListAsync());
        // Sin preferido gana el más barato (5.950 con IVA del 19 % son 5.000).
        Assert.Equal(cheap.Id, withoutPreferred.Link.Id);
        Assert.Equal(5000m, withoutPreferred.Cost?.UnitCost);

        expensive.SetPreferred(true, Now);
        var withPreferred = Assert.Single(await ListAsync());
        Assert.Equal(expensive.Id, withPreferred.Link.Id);
        Assert.Equal(20000m, withPreferred.Cost?.UnitCost);
        Assert.True(withPreferred.IsPreferred);
    }

    [Fact]
    public async Task ALinkedSupplierPrefersTheLinkItCanOrder()
    {
        // Un proveedor que hoy es mayorista pero tiene un vínculo externo (sin variante del mayorista), preferido, y otro de lista.
        var (supplierId, ordering) = AddWholesaler("Mayorista mixto", listPrice: 11900m);
        var external = _links.Seed(SupplierProduct.ForExternal(TenantId, supplierId, _variantId, "EXT", SupplierCost.From(3000m, "COP"), Now));
        external.SetPreferred(true, Now);

        var offer = Assert.Single(await ListAsync());

        Assert.Equal(ordering.Id, offer.Link.Id);
        Assert.NotNull(offer.Link.SupplierVariantId);
        // El costo es el de lista del vínculo que se puede pedir, y el proveedor sigue siendo el preferido.
        Assert.Equal(10000m, offer.Cost?.UnitCost);
        Assert.True(offer.IsPreferred);
    }

    [Fact]
    public async Task AFormerWholesalerDoesNotPutItsOldListLinkFirst()
    {
        // Tarjeta 690, CA-2: el proveedor ya no está vinculado a un mayorista, así que su vínculo con variante del mayorista (con un
        // costo guardado de cuando lo estuvo) no es de lista ni se puede pedir: gana el externo preferido. Con ALinkedSupplierPrefersTheLinkItCanOrder
        // cubre las dos mitades de «tiene variante del mayorista y el proveedor está vinculado».
        var supplierId = Guid.CreateVersion7();
        _suppliers.Add(supplierId, "Ex mayorista");
        var former = _links.Seed(SupplierProduct.LinkedTo(TenantId, supplierId, Guid.CreateVersion7(), "OLD", _variantId, Now));
        former.RecordCost(SupplierCost.From(1000m, "COP"), Now);
        var external = _links.Seed(SupplierProduct.ForExternal(TenantId, supplierId, _variantId, "EXT", SupplierCost.From(3000m, "COP"), Now));
        external.SetPreferred(true, Now);

        var offer = Assert.Single(await ListAsync());

        Assert.Equal(external.Id, offer.Link.Id);
        Assert.Equal(3000m, offer.Cost?.UnitCost);
    }

    [Fact]
    public async Task TheOfferOfOneSupplierIsFoundByItsDirectoryReference()
    {
        var supplierId = AddExternal("Barato", 6000m);
        AddExternal("Otro", 7000m);

        var offer = await Reader().FindAsync(TenantId, _suppliers.Suppliers[supplierId], _variantId, Ct);

        Assert.Equal(supplierId, offer!.Supplier.Id);
        Assert.Equal(6000m, offer.Cost?.UnitCost);
        Assert.Null(await Reader().FindAsync(
            TenantId, _suppliers.Add(Guid.CreateVersion7(), "Sin vínculo"), _variantId, Ct));
    }

    [Fact]
    public async Task ATiedCostBreaksByNameAndThenById()
    {
        var beta = AddExternal("Beta", 6000m);
        var alfa = AddExternal("Alfa", 6000m);

        var offers = await ListAsync();

        Assert.Equal([alfa, beta], offers.Select(offer => offer.Supplier.Id));
    }

    [Fact]
    public async Task ATiedCostAndNameBreaksBySupplierId()
    {
        var lower = new Guid("00000000-0000-7000-8000-000000000001");
        var higher = new Guid("00000000-0000-7000-8000-000000000002");
        AddExternal("Alfa", 6000m, supplierId: higher);
        AddExternal("Alfa", 6000m, supplierId: lower);

        var offers = await ListAsync();

        Assert.Equal([lower, higher], offers.Select(offer => offer.Supplier.Id));
    }

    [Fact]
    public async Task APendingLinkAndALinkToAnotherVariantAreNotOffers()
    {
        var supplierId = Guid.CreateVersion7();
        _suppliers.Add(supplierId, "Pendiente");
        _links.Seed(SupplierProduct.ForNewProduct(TenantId, supplierId, Guid.CreateVersion7(), "P-1", "Nuevo", "NEW-1", Now));
        _links.Seed(SupplierProduct.ForExternal(TenantId, supplierId, Guid.CreateVersion7(), "OTRA", SupplierCost.From(1000m, "COP"), Now));

        Assert.Empty(await ListAsync());
    }
}
