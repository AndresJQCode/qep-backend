using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 611, CA-4: el código sugerido para un producto nuevo. Libre = no lo usa una variante propia ni otro vínculo pendiente; si
/// el del proveedor no lo está, el primero libre con sufijo (<c>001-2</c>, <c>001-3</c>…), sin pasar de 60 caracteres.
/// </summary>
public sealed class OwnCodeSuggesterTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;

    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSupplierProductRepository _links = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OwnCodeSuggester Suggester() => new(_catalog, _links);

    [Fact]
    public async Task AFreeCodeIsSuggestedAsIs()
    {
        _catalog.Add("SEG-008", "Guante", 0m);

        Assert.Equal("001", await Suggester().SuggestAsync(TenantId, "001", Ct));
    }

    [Fact]
    public async Task ATakenCodeGetsTheFirstFreeSuffix()
    {
        _catalog.Add("001", "Interruptor", 0m);
        _catalog.Add("001-2", "Enchufe", 0m);

        Assert.Equal("001-3", await Suggester().SuggestAsync(TenantId, "001", Ct));
    }

    [Fact]
    public async Task ACodeChosenByAPendingLinkIsNotFree()
    {
        _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, PurchaseOrderTestData.SupplierId, Guid.CreateVersion7(), "001", "Guante nuevo", "001", PurchaseOrderTestData.Now));

        Assert.Equal("001-2", await Suggester().SuggestAsync(TenantId, "001", Ct));
    }

    // Tarjeta 628: al vincular una línea, el código que eligió el propio vínculo pendiente no cuenta como ocupado.
    [Fact]
    public async Task APendingLinkDoesNotTakeItsOwnChosenCode()
    {
        var pending = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, PurchaseOrderTestData.SupplierId, Guid.CreateVersion7(), "SKU-1", "Guante nuevo", "001-2", PurchaseOrderTestData.Now));

        var withExcept = await Suggester().TakenAsync(TenantId, ["001-2"], pending, Ct);
        var withoutExcept = await Suggester().TakenAsync(TenantId, ["001-2"], null, Ct);

        Assert.Empty(withExcept);
        Assert.Equal(["001-2"], withoutExcept);
    }

    // El vínculo sólo se excluye de los códigos pendientes: si una variante propia ya usa el código, está tomado.
    [Fact]
    public async Task ACodeOfAnOwnVariantIsTakenEvenIfThePendingLinkChoseIt()
    {
        _catalog.Add("001-2", "Interruptor", 0m);
        var pending = _links.Seed(SupplierProduct.ForNewProduct(
            TenantId, PurchaseOrderTestData.SupplierId, Guid.CreateVersion7(), "SKU-1", "Guante nuevo", "001-2", PurchaseOrderTestData.Now));

        var taken = await Suggester().TakenAsync(TenantId, ["001-2"], pending, Ct);

        Assert.Equal(["001-2"], taken);
    }

    [Fact]
    public async Task ACodeOfAnotherTenantIsNotInUse()
    {
        _links.Seed(SupplierProduct.ForNewProduct(
            Guid.CreateVersion7(), PurchaseOrderTestData.SupplierId, Guid.CreateVersion7(), "001", "Guante", "001", PurchaseOrderTestData.Now));

        Assert.Equal("001", await Suggester().SuggestAsync(TenantId, "001", Ct));
    }

    [Fact]
    public async Task ALongCodeIsTrimmedToFitTheSuffix()
    {
        var code = new string('A', SupplierProduct.NewProductCodeMaxLength);
        _catalog.Add(code, "Producto largo", 0m);

        var suggested = await Suggester().SuggestAsync(TenantId, code, Ct);

        Assert.Equal(new string('A', SupplierProduct.NewProductCodeMaxLength - 2) + "-2", suggested);
    }

    // Tarjeta 619: dos orígenes con el mismo código en una página no pueden recibir la misma sugerencia.
    [Fact]
    public async Task TwoSourcesWithTheSameCodeGetDifferentSuggestions()
    {
        _catalog.Add("001", "Interruptor", 0m);

        var suggestions = await Suggester().SuggestManyAsync(TenantId, ["001", "001"], Ct);

        Assert.Equal(["001-2", "001-3"], suggestions);
    }

    // Una consulta de códigos por ronda de candidatos, no una por origen ni una por candidato.
    // Cuenta lecturas porque es la única forma de probar que no hay un N+1 (mismo precedente: ProductSuppliersReaderTests).
    [Fact]
    public async Task ManySuggestionsAreReadInBatches()
    {
        _catalog.Add("001", "Interruptor", 0m);

        var suggestions = await Suggester().SuggestManyAsync(TenantId, ["001", "001", "001", "ABC", "ABC"], Ct);

        Assert.Equal(["001-2", "001-3", "001-4", "ABC", "ABC-2"], suggestions);
        Assert.Single(_catalog.ExistingCodeRequests);
    }

    // El sugeridor prueba los candidatos por lotes: pasado el primero sigue buscando en vez de rendirse.
    [Fact]
    public async Task ItKeepsLookingPastTheFirstBatchOfCandidates()
    {
        _catalog.Add("001", "Producto", 0m);
        foreach (var suffix in Enumerable.Range(2, 29))
        {
            _catalog.Add($"001-{suffix}", "Producto " + suffix, 0m);
        }

        Assert.Equal("001-31", await Suggester().SuggestAsync(TenantId, "001", Ct));
    }
}
