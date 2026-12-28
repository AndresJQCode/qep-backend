using Modules.Customers.Application;
using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 901: Customers escribe el evento con <see cref="CustomersIntegrationEvents.CustomerTaxDataChanged"/> y Quotations se suscribe con
/// <see cref="QuotationsSubscribedEvents.CustomerTaxDataChanged"/>: dos copias, porque ningún módulo referencia al otro. Si el nombre cambia
/// en una sola, los borradores dejan de seguir a su cliente sin error en ningún lado.
/// </summary>
public sealed class CustomerTaxDataChangedEventParityTests
{
    private const string Contract = "customers.customer.tax-data-changed.v1";

    [Fact]
    public void TheEventNameMatchesInBothModules() =>
        Assert.Equal(CustomersIntegrationEvents.CustomerTaxDataChanged, QuotationsSubscribedEvents.CustomerTaxDataChanged);

    [Fact]
    public void TheEventNameIsTheOneInTheContract()
    {
        Assert.Equal(Contract, CustomersIntegrationEvents.CustomerTaxDataChanged);
        Assert.Equal(Contract, QuotationsSubscribedEvents.CustomerTaxDataChanged);
    }
}
