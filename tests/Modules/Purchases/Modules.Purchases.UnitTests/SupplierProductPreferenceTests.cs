using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 619: varios vínculos nuevos a la misma variante en un solo guardado dejan un solo preferido. <c>MarkIfFirstAsync</c> uno por
/// uno marcaría varios: lee de la base y no ve los que aún no se guardan.
/// </summary>
public sealed class SupplierProductPreferenceTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeSupplierProductRepository _links = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SupplierProductPreference Preference() => new(_links);

    private static SupplierProduct NewLink(Guid variantId) =>
        SupplierProduct.LinkedTo(TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), "001", variantId, Now);

    [Fact]
    public async Task OnlyTheFirstOfSeveralNewLinksIsPreferred()
    {
        var variantId = Guid.CreateVersion7();
        var links = new[] { NewLink(variantId), NewLink(variantId), NewLink(variantId) };

        await Preference().MarkFirstAsync(links, Now, Ct);

        Assert.Equal([true, false, false], links.Select(link => link.IsPreferred).ToArray());
    }

    [Fact]
    public async Task AVariantThatAlreadyHasALinkKeepsItsPreferred()
    {
        var variantId = Guid.CreateVersion7();
        var existing = _links.Seed(NewLink(variantId));
        existing.SetPreferred(true, Now);
        var added = new[] { NewLink(variantId), NewLink(variantId) };

        await Preference().MarkFirstAsync(added, Now, Ct);

        Assert.All(added, link => Assert.False(link.IsPreferred));
        Assert.True(existing.IsPreferred);
    }

    // Cuenta lecturas porque es la única forma de probar que no hay un N+1 (mismo precedente: ProductSuppliersReaderTests).
    [Fact]
    public async Task EachVariantGetsItsOwn()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var links = new[] { NewLink(first), NewLink(second), NewLink(first), NewLink(second) };

        await Preference().MarkFirstAsync(links, Now, Ct);

        Assert.Equal([true, true, false, false], links.Select(link => link.IsPreferred).ToArray());
        // Una sola lectura de los vínculos que ya hay, no una por variante ni una por vínculo.
        Assert.Single(_links.ListByVariantsRequests);
    }

    // Un vínculo que ya está en la base y se reutiliza (huérfano) no cuenta como «otro» al decidir.
    [Fact]
    public async Task AReusedLinkDoesNotCountAsAnotherOne()
    {
        var variantId = Guid.CreateVersion7();
        var reused = _links.Seed(NewLink(variantId));

        await Preference().MarkFirstAsync([reused], Now, Ct);

        Assert.True(reused.IsPreferred);
    }
}
