using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La respuesta de cotización y de pedido dice si el documento discrimina el IVA (<c>itemizesTax</c>), para que la pantalla
/// pinte línea, envío y totales igual que el backend sin conocer la tabla de países.
/// </summary>
public sealed class ItemizesTaxResponseTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static QuotationBillingAccount? CompanyOf(string currency, string? country) => country is null
        ? null
        : new QuotationBillingAccount
        {
            CompanyId = Guid.CreateVersion7(),
            BankName = "Banco",
            AccountNumber = "12345678",
            Currency = currency,
            Country = country,
        };

    private static StubQuotationCustomerLookup Customers() => new(new QuotationCustomerRef(
        ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
        "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false));

    private static QuotationResponseComposer QuotationComposer() => new(
        Customers(),
        new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno"),
        new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>()),
        new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
        new FixedQuotationSettingsStore(),
        new StubQuotationWithholdingLookup(),
        new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
        new FixedTenantClock(Now));

    private static Quotation NewQuotation(string currency, string? country) => Quotation.Create(
        QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, AdvisorId, new DateOnly(2026, 12, 30),
        paymentMethod: null, notes: null, QuotationParties.Empty, CompanyOf(currency, country),
        defaultCurrency: currency, customerVatSurplus: false, customerWithholdings: [], MunicipalContext.None,
        AdvisorId, Now);

    [Theory]
    [InlineData("EUR", "ES", true)]
    [InlineData("EUR", "CO", false)]
    [InlineData("COP", null, true)]
    [InlineData("USD", "ES", false)]
    public async Task TheQuotationResponseSaysWhetherTheDocumentItemizesTax(string currency, string? country, bool expected)
    {
        var quotation = NewQuotation(currency, country);

        var response = await QuotationComposer().ComposeAsync(
            TenantId, quotation.ToDto(), TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.ItemizesTax);
    }

    // La vista previa de una cotización nueva devuelve el DTO del agregado sin id, número ni versión.
    [Fact]
    public async Task AQuotationPreviewKeepsItemizesTax()
    {
        var preview = NewQuotation("EUR", "ES").ToDto() with
        {
            Id = Guid.Empty,
            QuotationNumber = string.Empty,
            Version = 0,
        };

        var response = await QuotationComposer().ComposeAsync(TenantId, preview, TestContext.Current.CancellationToken);

        Assert.True(response.ItemizesTax);
    }

    private static OrderResponseComposer OrderComposer() => new(
        Customers(),
        new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno"),
        new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>()),
        new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
        new StubQuotationWithholdingLookup(),
        new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
        new StubQuotationBuyerAccountLookup(),
        new FixedTenantClock(Now),
        new StubTenantDirectory(),
        new StubOrderAvailableQuantityLookup(null));

    // Sin empresa sólo existe el cálculo previo: un pedido guardado siempre la tiene.
    private static Order NewOrder(string currency, string? country)
    {
        var header = new OrderHeader(ClientId, AdvisorId, currency, null, IsRetail: false, null, CustomerVatSurplus: false, []);
        OrderLineInput[] lines =
        [
            new(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 121m, 0m, 21, new QuotationProductSnapshot("ABC", "Aceite")),
        ];
        var orderDate = DateOnly.FromDateTime(Now.UtcDateTime);

        return CompanyOf(currency, country) is { } company
            ? Order.CreateManual(
                OrderId.New(), TenantId, "PED-2026-0001", header, QuotationParties.Empty, company, ShippingDetails.None,
                lines, null, AdvisorId, [], Now, orderDate)
            : Order.Preview(
                OrderId.New(), TenantId, "PED-2026-0001", header, QuotationParties.Empty, billingAccount: null,
                ShippingDetails.None, lines, null, AdvisorId, [], Now, orderDate);
    }

    // El camino de las acciones del pedido (/approve, /cancel…).
    [Theory]
    [InlineData("EUR", "ES", true)]
    [InlineData("EUR", "CO", false)]
    [InlineData("COP", null, true)]
    [InlineData("USD", "ES", false)]
    public async Task TheOrderResponseSaysWhetherTheDocumentItemizesTax(string currency, string? country, bool expected)
    {
        var order = NewOrder(currency, country);

        var response = await OrderComposer().ComposeOrderAsync(
            TenantId, order.ToDto(), TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.ItemizesTax);
    }

    // El camino del detalle, que también responden crear, editar y convertir.
    [Fact]
    public async Task TheOrderDetailCarriesItemizesTax()
    {
        var order = NewOrder("EUR", "ES");

        var response = await OrderComposer().ComposeAsync(
            TenantId, new OrderDetailDto(order.ToDto(), null, []), TestContext.Current.CancellationToken);

        Assert.True(response.Order.ItemizesTax);
    }
}
