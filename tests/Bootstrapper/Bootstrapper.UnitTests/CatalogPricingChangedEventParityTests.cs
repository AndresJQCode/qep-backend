using Modules.Catalog.Application;
using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 903: Catalog escribe el evento con <see cref="CatalogIntegrationEvents.PricingChanged"/> y Quotations se suscribe con
/// <see cref="QuotationsSubscribedEvents.CatalogPricingChanged"/>: dos copias, porque ningún módulo referencia al otro. Si el nombre
/// cambia en una sola, los borradores dejan de seguir al catálogo sin error en ningún lado. El cuerpo lo fijan por su literal
/// <c>CatalogPricingChangesTests</c> (lo que se escribe) y <c>CatalogEventPayloadsTests</c> (lo que se lee).
/// </summary>
public sealed class CatalogPricingChangedEventParityTests
{
    private const string Contract = "catalog.pricing.changed.v1";

    [Fact]
    public void TheEventNameMatchesInBothModules() =>
        Assert.Equal(CatalogIntegrationEvents.PricingChanged, QuotationsSubscribedEvents.CatalogPricingChanged);

    [Fact]
    public void TheEventNameIsTheOneInTheContract()
    {
        Assert.Equal(Contract, CatalogIntegrationEvents.PricingChanged);
        Assert.Equal(Contract, QuotationsSubscribedEvents.CatalogPricingChanged);
    }
}
