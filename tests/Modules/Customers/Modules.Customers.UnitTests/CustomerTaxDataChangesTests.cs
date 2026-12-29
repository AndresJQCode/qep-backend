using System.Text.Json;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure.Persistence;
using static Modules.Customers.UnitTests.CustomerDomainFixtures;

namespace Modules.Customers.UnitTests;

/// <summary>
/// Spec 901 §3.1: qué cambios de un cliente dejan <c>customers.customer.tax-data-changed.v1</c> en el outbox. El contexto no
/// abre conexión: el cliente se adjunta como si se acabara de leer y después se cambia por los métodos del agregado.
/// </summary>
public sealed class CustomerTaxDataChangesTests : IDisposable
{
    private static readonly DateTimeOffset Later = Now.AddHours(1);
    private static readonly Guid RateId = Guid.Parse("01900000-0000-7000-8000-000000000040");
    private static readonly Guid OtherRateId = Guid.Parse("01900000-0000-7000-8000-000000000041");

    private readonly CustomersDbContext _context = new CustomersDbContextFactory().CreateDbContext([]);

    public void Dispose() => _context.Dispose();

    private static Customer NewCustomer(Action<Customer>? arrange = null)
    {
        var customer = Create(IdentificationType.Nit, null);
        arrange?.Invoke(customer);
        return customer;
    }

    private Customer Loaded(Action<Customer>? arrange = null)
    {
        var customer = NewCustomer(arrange);
        _context.Attach(customer);
        return customer;
    }

    private static void Update(Customer customer, bool vatSurplus, string phone = "310 935 2187") =>
        customer.Update(
            customer.Name, null, Identification(IdentificationType.Nit), null, Colombian() with { Phone = phone },
            Commercial() with { VatSurplus = vatSurplus }, "VE", Later);

    private IReadOnlyList<CustomersOutboxMessage> Collect() => CustomerTaxDataChanges.Collect(_context.ChangeTracker);

    private static (Guid TenantId, Guid CustomerId) PayloadOf(CustomersOutboxMessage message)
    {
        using var payload = JsonDocument.Parse(message.PayloadJson);
        Assert.Equal(["tenantId", "customerId"], payload.RootElement.EnumerateObject().Select(property => property.Name));
        return (
            payload.RootElement.GetProperty("tenantId").GetGuid(),
            payload.RootElement.GetProperty("customerId").GetGuid());
    }

    private void AssertSingleMessageFor(Customer customer)
    {
        var message = Assert.Single(Collect());
        Assert.Equal("customers.customer.tax-data-changed.v1", message.EventName);
        Assert.Equal((TenantId, customer.Id.Value), PayloadOf(message));
    }

    [Fact]
    public void ChangingTheVatSurplusPublishesOneMessage()
    {
        var customer = Loaded();

        Update(customer, vatSurplus: true);

        var message = Assert.Single(Collect());
        Assert.Equal("customers.customer.tax-data-changed.v1", message.EventName);
        Assert.Equal((TenantId, customer.Id.Value), PayloadOf(message));
        Assert.Equal(customer.Id.Value.ToString(), message.CorrelationId);
        Assert.Equal(Later, message.OccurredAt);
    }

    [Fact]
    public void AddingAWithholdingRatePublishesOneMessage()
    {
        var customer = Loaded();

        customer.SetWithholdingTaxRates([RateId], Later);

        AssertSingleMessageFor(customer);
    }

    [Fact]
    public void RemovingAWithholdingRatePublishesOneMessage()
    {
        var customer = Loaded(value => value.SetWithholdingTaxRates([RateId], Now));

        customer.SetWithholdingTaxRates([], Later);

        AssertSingleMessageFor(customer);
    }

    [Fact]
    public void ChangingTheAgentCitiesPublishesOneMessage()
    {
        var customer = Loaded();

        customer.SetWithholdingAgentCities([new WithholdingAgentCityEntry("CO", "ReteICA", CityId)], Later);

        AssertSingleMessageFor(customer);
    }

    [Fact]
    public void ChangingEverythingAtOncePublishesASingleMessage()
    {
        var customer = Loaded(value => value.SetWithholdingTaxRates([RateId], Now));

        Update(customer, vatSurplus: true);
        customer.SetWithholdingTaxRates([OtherRateId], Later);
        customer.SetWithholdingAgentCities([new WithholdingAgentCityEntry("CO", "ReteICA", CityId)], Later);

        AssertSingleMessageFor(customer);
    }

    [Fact]
    public void SavingTheSameTaxDataPublishesNothing()
    {
        var customer = Loaded(value => value.SetWithholdingTaxRates([RateId], Now));

        Update(customer, vatSurplus: false, phone: "320 000 0000");
        customer.SetWithholdingTaxRates([RateId], Later);

        Assert.Empty(Collect());
    }

    [Fact]
    public void ANewCustomerPublishesNothing()
    {
        _context.Add(NewCustomer(value =>
        {
            value.SetWithholdingTaxRates([RateId], Now);
            value.SetWithholdingAgentCities([new WithholdingAgentCityEntry("CO", "ReteICA", CityId)], Now);
        }));

        Assert.Empty(Collect());
    }

    [Fact]
    public void ABillingProfileChangePublishesNothing()
    {
        var customer = Loaded();

        customer.EnsureBillingProfile(
            new CustomerBillingProfileDetails
            {
                Name = "Comercial Andina SAS",
                PersonType = "Juridica",
                IdentificationType = "NIT",
                IdentificationNumber = "900123456",
                Phone = "3001234567",
                Email = "facturas@andina.co",
                Address = "Cra 43A # 1-50",
                Country = "CO",
                CityId = CityId,
                WithholdingTaxRateIds = [RateId],
                VatSurplus = true
            },
            false,
            Later);

        Assert.Empty(Collect());
    }

    [Fact]
    public void MergingPublishesForTheSurvivor()
    {
        var survivor = Loaded();
        var first = Loaded();
        var second = Loaded();

        CustomerMergePlan.Create(survivor, [first, second]).MarkMerged(Later);

        AssertSingleMessageFor(survivor);
    }
}
