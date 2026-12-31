using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Los pedidos que nacen de la tienda pública: <see cref="Order.CreateFromStore"/> los guarda y
/// <see cref="Order.QuoteForStore"/> sólo los calcula.</summary>
public sealed class OrderStoreFactoryTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

    private static QuotationBillingAccount Account => new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "7542",
        Currency = "COP",
    };

    private static OrderHeader Header() =>
        new(Guid.CreateVersion7(), Advisor, "COP", null, IsRetail: true, null, false, []);

    private static OrderLineInput Line() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), 2m, 11_900m, 0m, 19, new QuotationProductSnapshot("ABC", "Aceite"));

    private static QuotationPartyDetails Billing() => new()
    {
        Name = "Ana Pérez",
        IdentificationNumber = "1020304050",
        IdentificationType = PartyIdentificationType.Cc,
        PersonType = PartyPersonType.Natural,
        Phone = "+573001112233",
        Email = "ana@example.com",
        Address = "Calle 1 # 2-3",
        DepartmentId = Guid.CreateVersion7(),
        CityId = Guid.CreateVersion7(),
    };

    private static QuotationPartyDetails Shipping() =>
        Billing() with { IdentificationNumber = null, IdentificationType = null, PersonType = null };

    private static QuotationParties Parties(
        QuotationPartyDetails? shipping = null, bool? vatSurplus = false) =>
        new(Billing(), shipping ?? Shipping(), BillingVatSurplus: vatSurplus);

    private static Order NewStoreOrder(QuotationParties parties) =>
        Order.CreateFromStore(
            OrderId.New(), TenantId, "PED-2026-0001", Header(), parties, Account, [Line()], null, Advisor, Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime),
            "store-checkout:abc");

    [Fact]
    public void CreateFromStoreKeepsTheBuyerAccount()
    {
        var buyer = Guid.CreateVersion7();
        var order = Order.CreateFromStore(
            OrderId.New(), TenantId, "PED-2026-0001", Header(), Parties(), Account, [Line()], null, Advisor, Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime),
            "store-checkout:abc", buyerAccountId: buyer);
        Assert.Equal(buyer, order.BuyerAccountId);
    }

    [Fact]
    public void CreateFromStoreWithCashOnDeliveryIsPendingCashOnDelivery()
    {
        var order = Order.CreateFromStore(
            OrderId.New(), TenantId, "PED-2026-0001", Header(), Parties(), Account, [Line()], null, Advisor, Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime),
            "store-checkout:abc", paymentMode: PaymentMode.CashOnDelivery);

        Assert.Equal(
            (PaymentMode.CashOnDelivery, OrderPaymentStatus.PaymentPending, (string?)null),
            (order.PaymentMode, order.PaymentStatus, order.PaymentMethod));
    }

    [Fact]
    public void CreateFromStoreWithoutPaymentModeStaysPrepaid() =>
        Assert.Equal(PaymentMode.Prepaid, NewStoreOrder(Parties()).PaymentMode);

    // Spec 2026-12-05 §3.5 (D-8): la tienda pública no guarda la IP del navegador.
    [Fact]
    public void CreateFromStoreLeavesTheBrowserIpEmpty() =>
        Assert.Null(NewStoreOrder(Parties()).BrowserIp);

    [Fact]
    public void CreateFromStoreWithoutABuyerLeavesItNull() =>
        Assert.Null(NewStoreOrder(Parties()).BuyerAccountId);

    [Fact]
    public void AStoreOrderKeepsAForeignTaxId()
    {
        var billing = Billing() with
        {
            IdentificationType = PartyIdentificationType.TaxId,
            Country = "US",
            CityName = "Miami",
            DepartmentId = null,
            CityId = null,
        };

        var order = NewStoreOrder(Parties() with { Billing = billing });

        var party = Assert.Single(order.Parties, p => p.Role == QuotationPartyRole.Billing);
        Assert.Equal((PartyIdentificationType.TaxId, "US"), (party.IdentificationType, party.Country));
    }

    [Fact]
    public void CreateFromStoreSetsSourceReferenceAndKey()
    {
        var order = NewStoreOrder(Parties());

        Assert.Equal(
            (OrderSource.Store, OrderPaymentStatus.PaymentPending, (string?)null, "store-checkout:abc"),
            (order.Source, order.PaymentStatus, order.ExternalReference, order.ExternalKey));
        Assert.Empty(order.PaymentProofs);
    }

    [Fact]
    public void AStoreOrderIsNotExternal()
    {
        var order = NewStoreOrder(Parties());

        var error = Assert.Throws<QuotationsDomainException>(() =>
            order.AttachExternalShipping(Shipping(), "Envío:", [], Now));

        Assert.Equal("order.order.source_invalid", error.Code);
    }

    [Fact]
    public void CreateExternalRejectsTheStoreSource()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            Order.CreateExternal(
                OrderId.New(), TenantId, "PED-2026-0001", Header(), Parties(), Account, [Line()],
                OrderPaymentStatus.PaymentPending, null, Advisor, [], Now,
                orderDate: DateOnly.FromDateTime(Now.UtcDateTime), OrderSource.Store, "T-0001",
                ShippingDetails.None, null, null, OrderLineCosts.None));

        Assert.Equal(ExternalOrderErrors.SourceInvalid, error.Code);
    }

    [Fact]
    public void QuoteForStoreHasNoClientAndIsNeverAManualOrder()
    {
        var quote = Order.QuoteForStore(TenantId, "COP", isRetail: true, [Line()], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

        Assert.Equal((Guid.Empty, OrderSource.Store), (quote.ClientId, quote.Source));
        Assert.Null(quote.BillingAccount);
        Assert.Equal(23_800m, quote.NetTotal);
    }

    [Fact]
    public void AStoreOrderIsDeliveredWithBothParties()
    {
        var order = NewStoreOrder(Parties());

        Assert.False(order.IsStorePickup);
        Assert.Equal(
            [QuotationPartyRole.Billing, QuotationPartyRole.Shipping],
            order.Parties.Select(party => party.Role).Order());
    }

    // Spec 2026-12-14 (correo opcional, D1): el pedido de la tienda vive sin correo.
    [Fact]
    public void AStoreOrderWithoutAPartyEmailIsCreated()
    {
        var order = NewStoreOrder(new QuotationParties(
            Billing() with { Email = null }, Shipping() with { Email = null }, BillingVatSurplus: false));

        Assert.Equal(2, order.Parties.Count);
        Assert.All(order.Parties, party => Assert.Null(party.Email));
    }

    // Spec 2026-12-14 (documento opcional, D1): el pedido de la tienda nace sin documento, pero nunca con medio par.
    private static QuotationPartyDetails BillingWithoutDocument() =>
        Billing() with { IdentificationNumber = null, IdentificationType = null };

    [Fact]
    public void AStoreOrderWithoutABillingDocumentIsCreated()
    {
        var order = NewStoreOrder(Parties() with { Billing = BillingWithoutDocument() });

        Assert.Null(order.Billing!.IdentificationNumber);
        Assert.Null(order.Billing.IdentificationType);
    }

    [Fact]
    public void AStoreOrderWithoutEmailNorDocumentIsCreated()
    {
        var order = NewStoreOrder(new QuotationParties(
            BillingWithoutDocument() with { Email = null }, Shipping() with { Email = null }, BillingVatSurplus: false));

        Assert.Equal(2, order.Parties.Count);
    }

    [Fact]
    public void AStoreOrderWithHalfABillingDocumentIsRejected()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewStoreOrder(Parties() with { Billing = Billing() with { IdentificationNumber = null } }));

        Assert.Equal("order.billing.identification_required", error.Code);
    }

    [Fact]
    public void AStoreOrderStillRequiresTheBillingTaxProfile()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewStoreOrder(Parties(vatSurplus: null)));

        Assert.Equal("order.billing.tax_profile_required", error.Code);
    }

    [Fact]
    public void AStoreOrderStillRequiresTheShippingAddress()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewStoreOrder(Parties(Shipping() with { CityId = null })));

        Assert.Equal(ExternalOrderErrors.ShippingPartyIncomplete, error.Code);
    }

    // Precio fijo del envío de la tienda (spec 2026-12-13): el flete llega armado, sin transportadora, y suma al total.
    [Fact]
    public void CreateFromStoreWithAChargedFreightAddsItToTheTotal()
    {
        var order = NewStoreOrderShipped(new ShippingDetails(null, null, FreightChargeMode.Charged, 12_000m, 19));
        var withoutFreight = NewStoreOrderShipped(null);

        Assert.Equal(
            (FreightChargeMode.Charged, 12_000m, 19, (Guid?)null),
            (order.FreightChargeMode, order.FreightAmount, order.FreightTaxPercentage, order.CarrierId));
        Assert.True(order.FreightTaxAmount > 0);
        Assert.Equal(withoutFreight.Total + 12_000m, order.Total);
    }

    [Fact]
    public void CreateFromStoreWithAFreeFreightIsFreeWithZero()
    {
        var order = NewStoreOrderShipped(new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 0));

        Assert.Equal((FreightChargeMode.Free, 0m), (order.FreightChargeMode, order.FreightAmount));
        Assert.Equal(NewStoreOrderShipped(null).Total, order.Total);
    }

    [Fact]
    public void CreateFromStoreWithoutShippingHasNone() =>
        Assert.Equal(ShippingDetails.None, NewStoreOrderShipped(null).ShippingDetails);

    [Fact]
    public void QuoteForStoreWithAFreightAddsItToTheTotal()
    {
        var quote = Order.QuoteForStore(TenantId, "COP", isRetail: true, [Line()], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime),
            shipping: new ShippingDetails(null, null, FreightChargeMode.Charged, 12_000m, 0));
        var withoutFreight = Order.QuoteForStore(TenantId, "COP", isRetail: true, [Line()], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

        Assert.Equal(withoutFreight.Total + 12_000m, quote.Total);
    }

    // Recoger en tienda (spec 2026-12-13): el pedido guarda la copia del punto y no lleva parte de entrega ni flete.
    [Fact]
    public void CreateFromStoreForPickupKeepsThePointCopyWithoutShipping()
    {
        var order = NewStoreOrderPickedUp(Parties() with { IsStorePickup = true }, PickupPoint());

        Assert.True(order.IsStorePickup);
        Assert.Equal(PickupPoint(), order.PickupPoint);
        Assert.Null(order.Shipping);
        Assert.Equal(ShippingDetails.None, order.ShippingDetails);
    }

    [Fact]
    public void APickupPointWithoutStorePickupIsRejected() =>
        Assert.Throws<ArgumentException>(() => NewStoreOrderPickedUp(Parties(), PickupPoint()));

    [Fact]
    public void CreateFromStoreWithoutPickupHasNoPoint() => Assert.Null(NewStoreOrder(Parties()).PickupPoint);

    // La consola recibe el punto dentro del pedido, también en la respuesta de /approve, /cancel…
    [Fact]
    public async Task TheOrderDtoAndResponseCarryThePickupPointCopy()
    {
        var order = NewStoreOrderPickedUp(Parties() with { IsStorePickup = true }, PickupPoint());
        var composer = new OrderResponseComposer(
            new StubQuotationCustomerLookup(new QuotationCustomerRef(
                order.ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
                "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false)),
            new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno"),
            new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>()),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
            new StubQuotationWithholdingLookup(),
            new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            new StubQuotationBuyerAccountLookup(),
            new FixedTenantClock(Now),
            new StubTenantDirectory(),
            new StubOrderAvailableQuantityLookup(null));

        var response = await composer.ComposeOrderAsync(TenantId, order.ToDto(), TestContext.Current.CancellationToken);

        var expected = new OrderPickupPointDto(
            "Bodega Centro", "Calle 10 # 5-20", "Medellín", "Lunes a viernes 8:00 a 17:00");
        Assert.Equal(expected, order.ToDto().PickupPoint);
        Assert.Equal(expected, response.PickupPoint);
        Assert.Null(NewStoreOrder(Parties()).ToDto().PickupPoint);
    }

    private static OrderPickupPoint PickupPoint() =>
        new("Bodega Centro", "Calle 10 # 5-20", "Medellín", "Lunes a viernes 8:00 a 17:00");

    private static Order NewStoreOrderPickedUp(QuotationParties parties, OrderPickupPoint pickupPoint) =>
        Order.CreateFromStore(
            OrderId.New(), TenantId, "PED-2026-0001", Header(), parties, Account, [Line()], null, Advisor, Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime), "store-checkout:abc", paymentMode: PaymentMode.Prepaid,
            pickupPoint: pickupPoint);

    private static Order NewStoreOrderShipped(ShippingDetails? shipping) =>
        Order.CreateFromStore(
            OrderId.New(), TenantId, "PED-2026-0001", Header(), Parties(), Account with { Country = "CO" }, [Line()], null,
            Advisor, Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime), "store-checkout:abc", shipping: shipping);
}
