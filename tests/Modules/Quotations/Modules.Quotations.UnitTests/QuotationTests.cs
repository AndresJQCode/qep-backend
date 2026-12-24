using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

public sealed class QuotationTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly ValidUntil = new(2026, 9, 30);

    private static readonly QuotationBillingAccount BillingAccount = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
    };

    private static Quotation NewQuotation(
        string? notes = null,
        QuotationParties? parties = null,
        QuotationBillingAccount? billingAccount = null,
        IReadOnlyList<WithholdingRate>? customerWithholdings = null,
        bool customerVatSurplus = false,
        DateOnly? validUntil = null,
        string defaultCurrency = "COP",
        QuotationKind kind = QuotationKind.Standard) =>
        Quotation.Create(
            QuotationId.New(),
            TenantId,
            "QUO-2026-0001",
            ClientId,
            AdvisorId,
            validUntil ?? ValidUntil,
            paymentMethod: "Transferencia bancaria",
            notes,
            parties ?? QuotationParties.Empty,
            billingAccount,
            defaultCurrency,
            customerVatSurplus,
            customerWithholdings ?? [],
            MunicipalContext.None,
            AdvisorId,
            Now,
            kind);

    private static QuotationBillingAccount BillingAccountIn(string currency) =>
        BillingAccount with { Currency = currency };

    [Fact]
    public void WithoutBillingAccountTheQuotationTakesTheTenantDefault()
    {
        var quotation = NewQuotation(billingAccount: null, defaultCurrency: "USD");

        Assert.Equal("USD", quotation.Currency);
    }

    [Fact]
    public void TheBillingAccountCurrencyWinsOverTheTenantDefault()
    {
        var quotation = NewQuotation(billingAccount: BillingAccountIn("COP"), defaultCurrency: "USD");

        Assert.Equal("COP", quotation.Currency);
    }

    [Fact]
    public void RemovingTheBillingAccountKeepsTheCurrency()
    {
        var quotation = NewQuotation(billingAccount: BillingAccountIn("USD"), defaultCurrency: "COP");

        quotation.UpdateDetails(
            null, null, null, QuotationParties.Empty, billingAccount: null, repricing: null,
            isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.Equal("USD", quotation.Currency);
    }

    [Fact]
    public void ABillingAccountInEurosMakesTheQuotationEuro()
    {
        var quotation = NewQuotation(billingAccount: BillingAccountIn("EUR"), defaultCurrency: "COP");

        Assert.Equal("EUR", quotation.Currency);
    }

    // Spec 2026-10-08 (Testing): moving a quotation to an EUR account reprices every line with
    // the EUR price the application resolved; the COP amounts are never carried over.
    [Fact]
    public void ChangingTheBillingAccountToEurRepricesEveryLine()
    {
        var quotation = NewQuotation(billingAccount: BillingAccountIn("COP"));
        var productId = Guid.CreateVersion7();
        quotation.AddItem(
            QuotationItemId.New(), productId, productId, quantity: 2, unitPrice: 100_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        quotation.UpdateDetails(
            null, null, null, QuotationParties.Empty, billingAccount: BillingAccountIn("EUR"),
            repricing: new Dictionary<Guid, QuotationItemPricing>
            {
                [productId] = new QuotationItemPricing(UnitPrice: 23m, DiscountPercentage: 0m, TaxPercentage: 19)
            },
            isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.Equal("EUR", quotation.Currency);
        var item = Assert.Single(quotation.Items);
        Assert.Equal(23m, item.UnitPrice);
    }

    // The pair of the test above: a line without an EUR price blocks the change instead of
    // keeping its COP amount under an EUR header.
    [Fact]
    public void ChangingTheBillingAccountToEurWithoutEveryLinePricedIsRefused()
    {
        var quotation = NewQuotation(billingAccount: BillingAccountIn("COP"));
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 2, unitPrice: 100_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(() => quotation.UpdateDetails(
            null, null, null, QuotationParties.Empty, billingAccount: BillingAccountIn("EUR"),
            repricing: new Dictionary<Guid, QuotationItemPricing>(),
            isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now));

        Assert.Equal("quotation.quotation.repricing_incomplete", error.Code);
        Assert.Equal("COP", quotation.Currency);
    }

    [Fact]
    public void CreateStartsAsDraftWithEmptyTotals()
    {
        var quotation = NewQuotation();

        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Equal(TenantId, quotation.TenantId);
        Assert.Equal(ClientId, quotation.ClientId);
        Assert.Equal(AdvisorId, quotation.AdvisorId);
        Assert.Equal(AdvisorId, quotation.CreatedBy);
        Assert.Null(quotation.UpdatedBy);
        Assert.Equal(Now, quotation.CreatedAt);
        Assert.Equal(Now, quotation.UpdatedAt);
        Assert.Equal(1, quotation.Version);
        Assert.Empty(quotation.Items);
        Assert.Equal(0m, quotation.Subtotal);
        Assert.Equal(0m, quotation.DiscountAmount);
        Assert.Equal(0m, quotation.TaxPercentage);
        Assert.Equal(0m, quotation.TaxAmount);
        Assert.Equal(0m, quotation.Total);
    }

    [Fact]
    public void CreateTrimsQuotationNumber()
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "  QUO-2026-0001  ", ClientId, AdvisorId,
            null, null, null, QuotationParties.Empty, null, "COP", false, [], MunicipalContext.None, AdvisorId, Now);

        Assert.Equal("QUO-2026-0001", quotation.QuotationNumber);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateRejectsBlankQuotationNumber(string number)
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            Quotation.Create(
                QuotationId.New(), TenantId, number, ClientId, AdvisorId,
                null, null, null, QuotationParties.Empty, null, "COP", false, [], MunicipalContext.None, AdvisorId, Now));

        Assert.Equal("quotation.quotation.number_required", error.Code);
    }

    [Fact]
    public void CreateRejectsQuotationNumberOverTwentyCharacters()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            Quotation.Create(
                QuotationId.New(), TenantId, new string('a', 21), ClientId, AdvisorId,
                null, null, null, QuotationParties.Empty, null, "COP", false, [], MunicipalContext.None, AdvisorId, Now));

        Assert.Equal("quotation.quotation.number_too_long", error.Code);
    }

    [Fact]
    public void CreateRejectsEmptyClientId()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            Quotation.Create(
                QuotationId.New(), TenantId, "QUO-2026-0001", Guid.Empty, AdvisorId,
                null, null, null, QuotationParties.Empty, null, "COP", false, [], MunicipalContext.None, AdvisorId, Now));

        Assert.Equal("quotation.quotation.client_required", error.Code);
    }

    // Escala de ejemplo del propio documento: 10-19 unidades, 5% de descuento.
    [Fact]
    public void AddItemComputesDiscountSubtotalAndTaxFromResolvedPercentages()
    {
        var quotation = NewQuotation();
        var productId = Guid.CreateVersion7();

        quotation.AddItem(
            QuotationItemId.New(), productId, productId, quantity: 10, unitPrice: 119_000m,
            discountPercentage: 5m, taxPercentage: 19, AdvisorId, Now);

        var item = Assert.Single(quotation.Items);
        Assert.Equal(productId, item.ProductId);
        Assert.Equal(10m, item.Quantity);
        Assert.Equal(119_000m, item.UnitPrice);
        Assert.Equal(5m, item.DiscountPercentage);
        // El precio viene con IVA incluido: 10 * 119_000 = 1_190_000; descuento 5% = 59_500;
        // cobrado = 1_130_500.
        Assert.Equal(50_000m, item.DiscountAmount); // sin IVA (spec 2026-11-23): 59.500 / 1,19
        // El IVA se extrae de lo cobrado (x 19/119 = 180_500), no se suma encima, y el
        // subtotal es lo que queda de base: 1_130_500 - 180_500 = 950_000.
        Assert.Equal(950_000m, item.Subtotal);
        Assert.Equal(19, item.TaxPercentage);
        Assert.Equal(180_500m, item.TaxAmount);
        Assert.Equal(1, item.Position);
    }

    [Fact]
    public void AddItemRecalculatesHeaderTotals()
    {
        var quotation = NewQuotation();

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 10, unitPrice: 119_000m,
            discountPercentage: 5m, taxPercentage: 19, AdvisorId, Now);

        // cobrado = 1_130_500 con IVA adentro; IVA extraido = 180_500; base = 950_000
        Assert.Equal(950_000m, quotation.Subtotal);
        Assert.Equal(50_000m, quotation.DiscountAmount);
        Assert.Equal(180_500m, quotation.TaxAmount);
        Assert.Equal(19m, quotation.TaxPercentage);
        Assert.Equal(1_130_500m, quotation.Total);
        Assert.Equal(2, quotation.Version);
    }

    // El impuesto de la cotización es la suma del de cada línea, no un único porcentaje sobre
    // el subtotal completo (RN-013): dos líneas con tasas distintas prueban justo eso.
    [Fact]
    public void AddItemSumsTaxAcrossLinesWithDifferentRates()
    {
        var quotation = NewQuotation();

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 100_000m,
            discountPercentage: 0m, taxPercentage: 0, AdvisorId, Now);

        // línea 1: 119_000 con 19% adentro -> base 100_000, IVA 19_000; línea 2: sin tasa, su
        // precio es todo base. Suma de bases = 200_000, suma de IVA = 19_000.
        Assert.Equal(200_000m, quotation.Subtotal);
        Assert.Equal(19_000m, quotation.TaxAmount);
        // tasa efectiva: 19_000 / 200_000 * 100 = 9.5
        Assert.Equal(9.5m, quotation.TaxPercentage);
    }

    [Fact]
    public void CustomerVatSurplusZeroesOutTheHeaderTaxRegardlessOfLineTaxRates()
    {
        var quotation = NewQuotation(customerVatSurplus: true);

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        Assert.Equal(100_000m, quotation.Subtotal);
        Assert.Equal(0m, quotation.TaxAmount);
        Assert.Equal(0m, quotation.TaxPercentage);
        Assert.Equal(100_000m, quotation.Total);
        Assert.Equal(0m, quotation.RetentionAmount);
        Assert.Equal(100_000m, quotation.NetTotal);
    }

    [Fact]
    public void CustomerWithRetentionComputesTwoPointFivePercentOfSubtotalAndSubtractsFromNetTotal()
    {
        var quotation = NewQuotation(
            billingAccount: BillingAccount, customerWithholdings: [TestWithholdings.RetefuenteCo]);

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        // 119_000 cobrados con el IVA adentro -> base 100_000 + IVA 19_000; la retención es el
        // 2.5% de la base: 2_500.
        Assert.Equal(100_000m, quotation.Subtotal);
        Assert.Equal(119_000m, quotation.Total);
        Assert.Equal(2_500m, quotation.RetentionAmount);
        Assert.Equal(116_500m, quotation.NetTotal);
    }

    [Fact]
    public void WithoutRetentionOrVatSurplusNetTotalEqualsTotalAndRetentionIsZero()
    {
        var quotation = NewQuotation();

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        Assert.Equal(0m, quotation.RetentionAmount);
        Assert.Equal(quotation.Total, quotation.NetTotal);
    }

    [Fact]
    public void AddItemRejectsTaxPercentageOutOfRange()
    {
        var quotation = NewQuotation();

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.AddItem(
                QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 101, AdvisorId, Now));

        Assert.Equal("quotation.item.tax_percentage_out_of_range", error.Code);
    }

    [Fact]
    public void AddItemAssignsIncrementingPosition()
    {
        var quotation = NewQuotation();

        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 0, AdvisorId, Now);
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 2, 2000m, 0m, 0, AdvisorId, Now);

        Assert.Equal([1, 2], quotation.Items.Select(item => item.Position));
    }

    [Fact]
    public void AddItemZeroPercentDiscountWhenQuantityOutsideAnyScale()
    {
        // Decisión confirmada: cantidad fuera de cualquier escala definida -> 0%, no bloquea.
        var quotation = NewQuotation();

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 3, unitPrice: 1000m,
            discountPercentage: 0m, taxPercentage: 0, AdvisorId, Now);

        var item = Assert.Single(quotation.Items);
        Assert.Equal(0m, item.DiscountPercentage);
        Assert.Equal(3000m, item.Subtotal);
    }

    [Fact]
    public void AddItemRejectsNonPositiveQuantity()
    {
        var quotation = NewQuotation();

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 0, 1000m, 0m, 0, AdvisorId, Now));

        Assert.Equal("quotation.item.quantity_invalid", error.Code);
    }

    [Fact]
    public void AddItemRejectsDiscountOutOfRange()
    {
        var quotation = NewQuotation();

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.AddItem(
                QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 100.01m, 0, AdvisorId, Now));

        Assert.Equal("quotation.item.discount_out_of_range", error.Code);
    }

    [Fact]
    public void UpdateItemQuantityRecalculatesLineAndHeaderTotals()
    {
        var quotation = NewQuotation();
        var itemId = QuotationItemId.New();
        quotation.AddItem(itemId, Guid.CreateVersion7(), Guid.CreateVersion7(), 5, 100_000m, 0m, 0, AdvisorId, Now);

        // Cantidad sube a 10 -> ahora cae en la escala de 5%.
        quotation.UpdateItemQuantity(itemId, 10, 5m, 0, AdvisorId, Now);

        var item = Assert.Single(quotation.Items);
        Assert.Equal(10m, item.Quantity);
        Assert.Equal(5m, item.DiscountPercentage);
        Assert.Equal(950_000m, item.Subtotal);
        Assert.Equal(950_000m, quotation.Subtotal);
    }

    [Fact]
    public void UpdateItemQuantityRejectsUnknownItem()
    {
        var quotation = NewQuotation();

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.UpdateItemQuantity(QuotationItemId.New(), 1, 0m, 0, AdvisorId, Now));

        Assert.Equal("quotation.item.not_found", error.Code);
    }

    [Fact]
    public void RemoveItemDropsLineAndRecalculatesTotals()
    {
        var quotation = NewQuotation();
        var keep = QuotationItemId.New();
        var drop = QuotationItemId.New();
        quotation.AddItem(keep, Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 0, AdvisorId, Now);
        quotation.AddItem(drop, Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 2000m, 0m, 0, AdvisorId, Now);

        quotation.RemoveItem(drop, AdvisorId, Now);

        var remaining = Assert.Single(quotation.Items);
        Assert.Equal(keep, remaining.Id);
        Assert.Equal(1000m, quotation.Subtotal);
    }

    [Fact]
    public void RemovingDeletedVariantsDropsTheirLinesAndBumpsTheVersion()
    {
        var quotation = NewQuotation();
        var variantA = Guid.CreateVersion7();
        var variantB = Guid.CreateVersion7();
        quotation.AddItem(QuotationItemId.New(), variantA, Guid.CreateVersion7(), 1, 1000m, 0m, 19, AdvisorId, Now);
        quotation.AddItem(QuotationItemId.New(), variantB, Guid.CreateVersion7(), 1, 2000m, 0m, 19, AdvisorId, Now);
        var onlyA = NewQuotation();
        onlyA.AddItem(QuotationItemId.New(), variantA, Guid.CreateVersion7(), 1, 1000m, 0m, 19, AdvisorId, Now);
        var versionBefore = quotation.Version;
        var updatedByBefore = quotation.UpdatedBy;
        var later = Now.AddHours(1);

        var removed = quotation.RemoveItemsOfDeletedVariants(new HashSet<Guid> { variantB }, later);

        Assert.Equal(1, removed);
        Assert.Equal(variantA, Assert.Single(quotation.Items).VariantId);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(later, quotation.UpdatedAt);
        Assert.Equal(updatedByBefore, quotation.UpdatedBy);
        Assert.Equal(onlyA.Total, quotation.Total);
    }

    [Fact]
    public void RemovingDeletedVariantsFromASentQuotationIsRejected()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        var variantA = Guid.CreateVersion7();
        var variantB = Guid.CreateVersion7();
        quotation.AddItem(QuotationItemId.New(), variantA, Guid.CreateVersion7(), 1, 1000m, 0m, 19, AdvisorId, Now);
        quotation.AddItem(QuotationItemId.New(), variantB, Guid.CreateVersion7(), 1, 2000m, 0m, 19, AdvisorId, Now);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);

        var error = Assert.Throws<QuotationsDomainException>(
            () => quotation.RemoveItemsOfDeletedVariants(new HashSet<Guid> { variantB }, Now));

        Assert.Equal("quotation.quotation.not_draft", error.Code);
        Assert.Equal(2, quotation.Items.Count);
    }

    [Fact]
    public void RemovingVariantsThatAreNotThereChangesNothing()
    {
        var quotation = NewQuotation();
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 19, AdvisorId, Now);
        var versionBefore = quotation.Version;

        var removed = quotation.RemoveItemsOfDeletedVariants(new HashSet<Guid> { Guid.CreateVersion7() }, Now.AddHours(1));

        Assert.Equal(0, removed);
        Assert.Equal(versionBefore, quotation.Version);
        Assert.Single(quotation.Items);
    }

    [Fact]
    public void UpdateDetailsReplacesEditableFieldsAndTouchesVersion()
    {
        var quotation = NewQuotation(notes: "nota original");
        var validUntil = new DateOnly(2026, 9, 30);
        var parties = new QuotationParties(
            new QuotationPartyDetails { Name = "Nombre alterno", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit }, Shipping: null);

        quotation.UpdateDetails(validUntil, "Efectivo", null, parties, null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.Equal(validUntil, quotation.ValidUntil);
        Assert.Equal("Efectivo", quotation.PaymentMethod);
        Assert.Null(quotation.Notes);
        Assert.Equal("Nombre alterno", quotation.Billing?.Name);
        Assert.Null(quotation.Shipping);
        Assert.Equal(2, quotation.Version);
        Assert.Equal(AdvisorId, quotation.UpdatedBy);
    }

    // Una cotizacion nueva se entrega: recoger en tienda es una eleccion explicita de quien
    // cotiza, no el default.
    [Fact]
    public void CreateDefaultsToDeliveryInsteadOfStorePickup()
    {
        var quotation = NewQuotation();

        Assert.False(quotation.IsStorePickup);
    }

    // Recoger en tienda gana: si el request trae ademas una parte de entrega, no queda fila de
    // Shipping. La facturacion no tiene nada que ver con como se entrega.
    [Fact]
    public void CreateWithStorePickupDropsTheShippingPartyAndKeepsTheBilling()
    {
        var parties = new QuotationParties(
            new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit },
            new QuotationPartyDetails { Name = "Bodega Fontibon", Address = "Zona Franca" },
            IsStorePickup: true);

        var quotation = NewQuotation(parties: parties);

        Assert.True(quotation.IsStorePickup);
        Assert.Null(quotation.Shipping);
        Assert.Equal("Sede administrativa", quotation.Billing?.Name);
    }

    [Fact]
    public void UpdateDetailsToStorePickupClearsAnExistingShippingParty()
    {
        var quotation = NewQuotation(parties: new QuotationParties(
            Billing: null, new QuotationPartyDetails { Name = "Bodega Fontibon" }));

        quotation.UpdateDetails(
            ValidUntil, "Efectivo", null,
            new QuotationParties(
                Billing: null,
                new QuotationPartyDetails { Name = "Bodega Fontibon" },
                IsStorePickup: true),
            null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.True(quotation.IsStorePickup);
        Assert.Null(quotation.Shipping);
        Assert.Empty(quotation.Parties);
    }

    // UpdateDetails reemplaza el recurso entero: un PATCH que no dice "recoger en tienda" vuelve
    // a la entrega, igual que una parte que no viene vuelve a los datos del cliente.
    [Fact]
    public void UpdateDetailsWithoutStorePickupReturnsToDelivery()
    {
        var quotation = NewQuotation(parties: QuotationParties.Empty with { IsStorePickup = true });

        quotation.UpdateDetails(
            ValidUntil, "Efectivo", null, QuotationParties.Empty, null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.False(quotation.IsStorePickup);
    }

    // Cambiar el cliente borra las partes porque copiaron al cliente viejo. Recoger en tienda no
    // copia nada del cliente: es como se entrega, y sigue valiendo para el nuevo.
    [Fact]
    public void ChangeClientKeepsStorePickup()
    {
        var quotation = NewQuotation(parties: QuotationParties.Empty with { IsStorePickup = true });

        quotation.ChangeClient(Guid.CreateVersion7(), false, [], MunicipalContext.None, AdvisorId, Now);

        Assert.True(quotation.IsStorePickup);
        Assert.Null(quotation.Shipping);
    }

    // Una cotizacion nueva factura a los datos del cliente: consumidor final es una eleccion
    // explicita de quien cotiza.
    [Fact]
    public void CreateDefaultsToBillingTheCustomer()
    {
        var quotation = NewQuotation();

        Assert.False(quotation.BillsToFinalConsumer);
    }

    // Consumidor final apaga la retencion y el excedente de IVA del cliente. Los snapshots del
    // cliente quedan intactos: son los que vuelven al desmarcar.
    [Fact]
    public void BillingToTheFinalConsumerChargesVatAndDropsRetention()
    {
        var quotation = NewQuotation(
            parties: QuotationParties.Empty with { BillsToFinalConsumer = true },
            billingAccount: BillingAccount, customerWithholdings: [TestWithholdings.RetefuenteCo],
            customerVatSurplus: true);

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        Assert.True(quotation.BillsToFinalConsumer);
        // 119_000 con el IVA del 19% adentro -> base 100_000 + IVA 19_000, que ahora se cobra.
        Assert.Equal(100_000m, quotation.Subtotal);
        Assert.Equal(19_000m, quotation.TaxAmount);
        Assert.Equal(19m, quotation.TaxPercentage);
        Assert.Equal(119_000m, quotation.Total);
        Assert.Equal(0m, quotation.RetentionAmount);
        Assert.Equal(119_000m, quotation.NetTotal);
        Assert.Single(quotation.CustomerWithholdings);
        Assert.True(quotation.CustomerVatSurplus);
        Assert.Empty(quotation.AppliedWithholdings);
        Assert.False(quotation.AppliesVatSurplus);
    }

    // El camino real es el PATCH del encabezado: marcarlo ahi tambien recalcula.
    [Fact]
    public void UpdateDetailsToTheFinalConsumerRecalculatesTheTotals()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount, customerWithholdings: [TestWithholdings.RetefuenteCo], customerVatSurplus: true);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        Assert.Equal(2_500m, quotation.RetentionAmount);

        quotation.UpdateDetails(
            ValidUntil, "Efectivo", null,
            QuotationParties.Empty with { BillsToFinalConsumer = true },
            BillingAccount, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.True(quotation.BillsToFinalConsumer);
        Assert.Equal(19_000m, quotation.TaxAmount);
        Assert.Equal(0m, quotation.RetentionAmount);
        Assert.Equal(119_000m, quotation.NetTotal);
        Assert.Equal(3, quotation.Version);
    }

    private static readonly QuotationBillingAccount SpanishAccount = BillingAccount with
    {
        Currency = "EUR",
        Country = "ES",
    };

    private static Quotation FinalConsumerQuotation(QuotationBillingAccount? account, decimal unitPrice = 0m)
    {
        var quotation = NewQuotation(
            parties: QuotationParties.Empty with { BillsToFinalConsumer = true },
            billingAccount: account);
        if (unitPrice > 0m)
        {
            quotation.AddItem(
                QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: unitPrice,
                discountPercentage: 0m, taxPercentage: 0, AdvisorId, Now);
        }

        return quotation;
    }

    [Fact]
    public void ASpanishFinalConsumerQuotationResolvesWithoutDocument()
    {
        var quotation = FinalConsumerQuotation(SpanishAccount);

        var finalConsumer = Assert.IsType<BuildingBlocks.Domain.Identification.FinalConsumerIdentity>(quotation.FinalConsumer);
        Assert.Equal("Consumidor final", finalConsumer.Name);
        Assert.Null(finalConsumer.IdentificationNumber);
        Assert.True(finalConsumer.SimplifiedInvoice);
    }

    [Fact]
    public void AFinalConsumerQuotationWithoutBillingAccountUsesTheColombianRule()
    {
        var quotation = FinalConsumerQuotation(account: null);

        Assert.Equal("222222222222", quotation.FinalConsumer?.IdentificationNumber);
    }

    [Fact]
    public void AnAccountWithoutCountryUsesTheColombianRule()
    {
        var quotation = FinalConsumerQuotation(BillingAccount with { Country = null });

        Assert.Equal("222222222222", quotation.FinalConsumer?.IdentificationNumber);
        Assert.False(quotation.FinalConsumer?.SimplifiedInvoice);
    }

    [Fact]
    public void AQuotationNotBilledToTheFinalConsumerHasNone()
    {
        var quotation = NewQuotation(billingAccount: SpanishAccount);

        Assert.Null(quotation.FinalConsumer);
    }

    [Fact]
    public void SendingASpanishFinalConsumerQuotationOverTheLimitIs422()
    {
        var quotation = FinalConsumerQuotation(SpanishAccount, unitPrice: 400.01m);

        var error = Assert.Throws<BuildingBlocks.Domain.Identification.FinalConsumerOverLimitException>(
            quotation.EnsureSendable);

        Assert.Equal("quotation.billing.final_consumer_over_limit", error.Code);
        Assert.Equal(400m, error.ProblemExtensions["limit"]);
        Assert.Equal("EUR", error.ProblemExtensions["currency"]);
    }

    [Fact]
    public void ConvertingASpanishFinalConsumerQuotationOverTheLimitIs422()
    {
        var quotation = FinalConsumerQuotation(SpanishAccount, unitPrice: 400.01m);

        var error = Assert.Throws<BuildingBlocks.Domain.Identification.FinalConsumerOverLimitException>(
            quotation.EnsureConvertibleToOrder);

        Assert.Equal("quotation.billing.final_consumer_over_limit", error.Code);
    }

    [Fact]
    public void ASpanishFinalConsumerQuotationAtTheLimitIsSendable()
    {
        var quotation = FinalConsumerQuotation(SpanishAccount, unitPrice: 400m);

        quotation.EnsureSendable();
        quotation.EnsureConvertibleToOrder();
    }

    // Desmarcar no vuelve a consultar al cliente: los snapshots nunca se pisaron, asi que la
    // retencion y el excedente vuelven solos.
    [Fact]
    public void UnmarkingTheFinalConsumerRestoresTheCustomerRetentionAndVatSurplus()
    {
        var quotation = NewQuotation(
            parties: QuotationParties.Empty with { BillsToFinalConsumer = true },
            billingAccount: BillingAccount, customerWithholdings: [TestWithholdings.RetefuenteCo],
            customerVatSurplus: true);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        quotation.UpdateDetails(
            ValidUntil, "Efectivo", null, QuotationParties.Empty, BillingAccount, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.False(quotation.BillsToFinalConsumer);
        Assert.Equal(0m, quotation.TaxAmount);
        Assert.Equal(100_000m, quotation.Total);
        Assert.Equal(2_500m, quotation.RetentionAmount);
        Assert.Equal(97_500m, quotation.NetTotal);
    }

    // Con datos propios de facturacion, quien responde retencion/excedente de IVA es la parte
    // (sus selectores y su respuesta) y no la foto del cliente -- el cliente ya no es a quien se le factura.
    [Fact]
    public void AnOwnBillingPartyAnsweringYesAppliesRetentionAndVatSurplusRegardlessOfTheCustomer()
    {
        var ownBilling = new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit };
        var quotation = NewQuotation(
            parties: new QuotationParties(
                ownBilling, Shipping: null, BillingVatSurplus: true),
            billingAccount: BillingAccount,
            customerVatSurplus: false);
        quotation.SetBillingWithholdings([TestWithholdings.RetefuenteCo], AdvisorId, Now);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        Assert.Single(quotation.AppliedWithholdings);
        Assert.True(quotation.AppliesVatSurplus);
        Assert.Equal(2_500m, quotation.RetentionAmount);
        Assert.Equal(0m, quotation.TaxAmount);
    }

    // Misma idea al reves: el cliente aplica retencion/excedente, pero la parte propia contesto
    // que no -- lo que dice la parte gana porque a ella se le factura.
    [Fact]
    public void AnOwnBillingPartyAnsweringNoIgnoresACustomerThatDoesApply()
    {
        var ownBilling = new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit };
        var quotation = NewQuotation(
            parties: new QuotationParties(
                ownBilling, Shipping: null, BillingVatSurplus: false),
            billingAccount: BillingAccount, customerWithholdings: [TestWithholdings.RetefuenteCo],
            customerVatSurplus: true);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        Assert.Empty(quotation.AppliedWithholdings);
        Assert.False(quotation.AppliesVatSurplus);
        Assert.Equal(0m, quotation.RetentionAmount);
        Assert.Equal(19_000m, quotation.TaxAmount);
    }

    // Sin fila de facturacion propia, la pregunta ni se hace: manda el cliente, como antes.
    [Fact]
    public void WithoutAnOwnBillingPartyTheCustomerSnapshotStillDrivesTaxes()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount, customerWithholdings: [TestWithholdings.RetefuenteCo], customerVatSurplus: false);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        Assert.Null(quotation.PartyVatSurplus);
        Assert.Single(quotation.AppliedWithholdings);
        Assert.False(quotation.AppliesVatSurplus);
    }

    // ChangeClient borra la fila de facturacion propia (US-2): la pregunta de excedente que
    // dependia de esa fila vuelve a "sin contestar" en vez de arrastrar la respuesta vieja.
    [Fact]
    public void ChangeClientResetsTheOwnBillingPartyTaxProfileAnswers()
    {
        var ownBilling = new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit };
        var quotation = NewQuotation(
            parties: new QuotationParties(
                ownBilling, Shipping: null,
                BillingVatSurplus: true));

        quotation.ChangeClient(
            Guid.CreateVersion7(), customerVatSurplus: false, customerWithholdings: [],
            MunicipalContext.None,
            AdvisorId, Now);

        Assert.Null(quotation.Billing);
        Assert.Null(quotation.PartyVatSurplus);
    }

    // Nombre y NIT de consumidor final son fijos: una parte propia al lado diria otro nombre para
    // la misma factura. Se rechaza en vez de elegir una en silencio.
    [Fact]
    public void CreateRejectsTheFinalConsumerWithABillingParty()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewQuotation(parties: new QuotationParties(
                new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit },
                Shipping: null,
                BillsToFinalConsumer: true)));

        Assert.Equal("quotation.billing.final_consumer_conflict", error.Code);
    }

    [Fact]
    public void CreateRejectsTheFinalConsumerWithTheBusinessName()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewQuotation(parties: QuotationParties.Empty with
            {
                BillingUsesBusinessName = true,
                BillsToFinalConsumer = true,
            }));

        Assert.Equal("quotation.billing.final_consumer_conflict", error.Code);
    }

    // El rechazo llega antes de tocar nada: un PATCH que falla no deja la mitad del encabezado
    // aplicada.
    [Fact]
    public void UpdateDetailsRejectsTheFinalConsumerWithABillingPartyWithoutChangingAnything()
    {
        var quotation = NewQuotation(notes: "nota original");

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.UpdateDetails(
                ValidUntil, "Efectivo", "nota nueva",
                new QuotationParties(
                    new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit },
                    Shipping: null,
                    BillsToFinalConsumer: true),
                null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now));

        Assert.Equal("quotation.billing.final_consumer_conflict", error.Code);
        Assert.Equal("nota original", quotation.Notes);
        Assert.Null(quotation.Billing);
        Assert.False(quotation.BillsToFinalConsumer);
        Assert.Equal(1, quotation.Version);
    }

    [Fact]
    public void UpdateDetailsRejectsTheFinalConsumerWithTheBusinessName()
    {
        var quotation = NewQuotation();

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.UpdateDetails(
                ValidUntil, "Efectivo", null,
                QuotationParties.Empty with
                {
                    BillingUsesBusinessName = true,
                    BillsToFinalConsumer = true,
                },
                null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now));

        Assert.Equal("quotation.billing.final_consumer_conflict", error.Code);
    }

    // Un cliente nuevo arranca con la facturacion por defecto, igual que BillingUsesBusinessName:
    // la decision de facturar a consumidor final se tomo mirando al cliente anterior.
    [Fact]
    public void ChangeClientResetsTheFinalConsumer()
    {
        var quotation = NewQuotation(
            parties: QuotationParties.Empty with { BillsToFinalConsumer = true }, billingAccount: BillingAccount);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        quotation.ChangeClient(
            Guid.CreateVersion7(), customerVatSurplus: false, customerWithholdings: [TestWithholdings.RetefuenteCo],
            MunicipalContext.None,
            AdvisorId, Now);

        Assert.False(quotation.BillsToFinalConsumer);
        Assert.Equal(2_500m, quotation.RetentionAmount);
    }

    [Fact]
    public void SendMarksAsSentAndStampsSentAt()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);

        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);

        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(Now, quotation.SentAt);
        Assert.Equal(2, quotation.Version);
    }

    [Fact]
    public void SendRejectsAQuotationWithoutAValidityDate()
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, AdvisorId,
            validUntil: null, null, null, QuotationParties.Empty, null, "COP", false, [], MunicipalContext.None, AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None));

        Assert.Equal("quotation.quotation.valid_until_required", error.Code);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
    }

    [Fact]
    // Reenviar una cotización que no cambió es un caso legítimo: al cliente se le puede haber
    // perdido el mensaje. El reenvío pisa SentAt en vez de conservar el del envío anterior. El
    // documento no se regenera si nada cambió -- eso lo decide `QuotationPdf.IsStaleFor`, fuera
    // de este agregado.
    public void SendResendsASentQuotationThatDidNotChange()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        var later = Now.AddHours(3);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);

        quotation.Send(AdvisorId, later, QuotationProductSnapshot.None);

        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(later, quotation.SentAt);
        Assert.Equal(3, quotation.Version);
    }

    [Fact]
    // El botón sigue disponible después de enviar — es lo que hace posible el reenvío. Y un
    // reenvío no deja la cotización "con cambios": Send deja SentAt y UpdatedAt en el mismo
    // instante, igual que el primer envío.
    public void CanBeSentStaysTrueAfterSendingWithoutChanges()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);

        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);

        Assert.True(quotation.CanBeSent);
        Assert.False(quotation.HasChangesSinceSent);
    }

    [Theory]
    [InlineData(QuotationStatus.Voided)]
    [InlineData(QuotationStatus.Expired)]
    // Abrir el reenvío no abre las transiciones que ya estaban cerradas: una anulada o una
    // vencida no vuelven a Sent.
    public void SendStillRejectsAQuotationThatIsNotDraftOrSent(QuotationStatus status)
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        if (status == QuotationStatus.Voided)
        {
            quotation.Void(AdvisorId, Now);
        }
        else
        {
            quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
            quotation.Expire(Now.AddDays(60));
        }

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.Send(AdvisorId, Now.AddDays(61), QuotationProductSnapshot.None));

        Assert.Equal("quotation.quotation.not_draft", error.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VoidWorksFromDraftOrSent(bool sendFirst)
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        if (sendFirst)
        {
            quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        }

        quotation.Void(AdvisorId, Now);

        Assert.Equal(QuotationStatus.Voided, quotation.Status);
    }

    [Fact]
    public void VoidRejectsAnAlreadyVoidedQuotation()
    {
        var quotation = NewQuotation();
        quotation.Void(AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(() => quotation.Void(AdvisorId, Now));

        Assert.Equal("quotation.quotation.not_editable", error.Code);
    }

    // Eliminar (tarjeta 604): sólo un borrador que nunca salió; el borrado es lógico y sube la versión.
    [Fact]
    public void ADraftThatNeverLeftCanBeDeleted()
    {
        var quotation = NewQuotation();
        var other = new MemberId(Guid.CreateVersion7());
        var versionBefore = quotation.Version;
        var deletedAt = Now.AddMinutes(5);

        Assert.True(quotation.CanBeDeleted);

        quotation.Delete(other, deletedAt);

        Assert.Equal(deletedAt, quotation.DeletedAt);
        Assert.Equal(other, quotation.UpdatedBy);
        Assert.Equal(deletedAt, quotation.UpdatedAt);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
    }

    [Theory]
    [InlineData(QuotationStatus.Sent)]
    [InlineData(QuotationStatus.Voided)]
    [InlineData(QuotationStatus.Expired)]
    [InlineData(QuotationStatus.Converted)]
    [InlineData(QuotationStatus.Draft)]
    public void AQuotationThatLeftTheDraftCannotBeDeleted(QuotationStatus status)
    {
        var quotation = status == QuotationStatus.Draft
            ? NewProjectPlanQuotation()
            : ConvertibleSentQuotation();
        if (status is not (QuotationStatus.Sent or QuotationStatus.Draft))
        {
            MoveTo(quotation, status);
        }

        AssertNotDeletable(quotation);
    }

    [Fact]
    public void AnAlreadyDeletedQuotationCannotBeDeletedAgain()
    {
        var quotation = NewQuotation();
        quotation.Delete(AdvisorId, Now);

        Assert.False(quotation.CanBeDeleted);
        AssertNotDeletable(quotation);
    }

    private static Quotation NewProjectPlanQuotation() =>
        Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0002", ClientId, AdvisorId,
            new ProjectPlanHeader("Portal", "Un portal", Guid.CreateVersion7(), new DateOnly(2027, 2, 1)),
            "COP", false, [], AdvisorId, Now);

    // Lanza y no cambia nada: ni la marca, ni el autor, ni la versión.
    private static void AssertNotDeletable(Quotation quotation)
    {
        var versionBefore = quotation.Version;
        var deletedBefore = quotation.DeletedAt;
        var updatedBy = quotation.UpdatedBy;

        Assert.False(quotation.CanBeDeleted);
        Assert.Throws<InvalidOperationException>(() => quotation.Delete(AdvisorId, Now.AddDays(1)));

        Assert.Equal(versionBefore, quotation.Version);
        Assert.Equal(deletedBefore, quotation.DeletedAt);
        Assert.Equal(updatedBy, quotation.UpdatedBy);
    }

    // US-10: se puede editar en Draft y Sent, pero no despues de anulada -- US-11 dice
    // explicitamente que una cotizacion anulada "queda de solo lectura".
    [Fact]
    public void EditingAVoidedQuotationIsRejected()
    {
        var quotation = NewQuotation();
        quotation.Void(AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 0, AdvisorId, Now));
        Assert.Equal("quotation.quotation.not_editable", error.Code);

        var updateError = Assert.Throws<QuotationsDomainException>(() =>
            quotation.UpdateDetails(null, null, null, QuotationParties.Empty, null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now));
        Assert.Equal("quotation.quotation.not_editable", updateError.Code);
    }

    [Fact]
    public void EditingASentQuotationIsAllowed()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);

        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 0, AdvisorId, Now);

        Assert.Single(quotation.Items);
    }

    [Fact]
    public void ExpireMovesASentQuotationToExpired()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        var updatedByBeforeExpiring = quotation.UpdatedBy;

        quotation.Expire(Now);

        Assert.Equal(QuotationStatus.Expired, quotation.Status);
        // Sin actor humano: UpdatedBy no cambia con el vencimiento automatico.
        Assert.Equal(updatedByBeforeExpiring, quotation.UpdatedBy);
    }

    [Fact]
    public void ExpireRejectsAQuotationThatIsNotSent()
    {
        var quotation = NewQuotation();

        var error = Assert.Throws<QuotationsDomainException>(() => quotation.Expire(Now));

        Assert.Equal("quotation.quotation.not_sent", error.Code);
    }

    [Fact]
    public void EditingAnExpiredQuotationIsRejected()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        quotation.Expire(Now);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 0, AdvisorId, Now));

        Assert.Equal("quotation.quotation.not_editable", error.Code);
    }

    // EnsureConvertibleToOrder sigue siendo solo el guard de precondicion, sin mutar nada: quien
    // pasa la cotizacion a Converted es ConvertToOrder, que lo llama primero. CanBeConvertedToOrder
    // y la pantalla dependen de que preguntar no cambie el estado.
    [Fact]
    public void EnsureConvertibleToOrderDoesNotThrowOrChangeStatusForASentQuotation()
    {
        // Con todo lo que el pedido hereda: productos, vigencia, forma de pago y cuenta de cobro.
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        var versionBeforeConverting = quotation.Version;

        quotation.EnsureConvertibleToOrder();

        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(versionBeforeConverting, quotation.Version);
    }

    // A pedido (2026-09) ya no hace falta haberla enviado: un borrador con los cuatro datos que
    // el pedido hereda se convierte igual que uno ya enviado.
    [Fact]
    public void EnsureConvertibleToOrderDoesNotThrowForADraftWithEverythingAOrderNeeds()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        quotation.EnsureConvertibleToOrder();

        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.True(quotation.CanBeConvertedToOrder);
    }

    [Fact]
    public void EnsureConvertibleToOrderRejectsAVoidedQuotation()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        quotation.Void(AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(
            () => quotation.EnsureConvertibleToOrder());

        Assert.Equal("quotation.quotation.status_not_convertible", error.Code);
        Assert.False(quotation.CanBeConvertedToOrder);
    }

    [Fact]
    public void EnsureConvertibleToOrderRejectsAnExpiredQuotation()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        quotation.Expire(Now);

        var error = Assert.Throws<QuotationsDomainException>(
            () => quotation.EnsureConvertibleToOrder());

        Assert.Equal("quotation.quotation.status_not_convertible", error.Code);
    }

    // Convertir en pedido deja la cotización en Converted, venga de Draft o de Sent: es el mismo
    // hecho para el agregado, y lo que queda es un documento de sólo lectura con su pedido.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToOrderMovesTheQuotationToConverted(bool sendFirst)
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        if (sendFirst)
        {
            quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        }

        var versionBeforeConverting = quotation.Version;
        var convertedBy = new MemberId(Guid.CreateVersion7());
        var convertedAt = Now.AddHours(2);

        quotation.ConvertToOrder(convertedBy, convertedAt, QuotationProductSnapshot.None);

        Assert.Equal(QuotationStatus.Converted, quotation.Status);
        Assert.Equal(convertedBy, quotation.UpdatedBy);
        Assert.Equal(convertedAt, quotation.UpdatedAt);
        Assert.Equal(versionBeforeConverting + 1, quotation.Version);
        Assert.False(quotation.CanBeConvertedToOrder);
        Assert.False(quotation.CanBeSent);
    }

    // Una ya convertida tampoco se convierte de nuevo: el estado lo corta antes de que el índice
    // único de Order.QuotationId tenga que hacerlo.
    [Theory]
    [InlineData(QuotationStatus.Voided)]
    [InlineData(QuotationStatus.Expired)]
    [InlineData(QuotationStatus.Converted)]
    public void ConvertToOrderRejectsAQuotationThatIsNotDraftOrSent(QuotationStatus status)
    {
        var quotation = ConvertibleSentQuotation();
        MoveTo(quotation, status);
        var versionBefore = quotation.Version;

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.ConvertToOrder(AdvisorId, Now.AddDays(61), QuotationProductSnapshot.None));

        Assert.Equal("quotation.quotation.status_not_convertible", error.Code);
        Assert.Equal(status, quotation.Status);
        Assert.Equal(versionBefore, quotation.Version);
    }

    // ConvertToOrder no se salta ninguna precondición de EnsureConvertibleToOrder, y si una falla
    // la cotización se queda como estaba.
    [Fact]
    public void ConvertToOrderStillEnforcesThePreconditionsWithoutChangingTheStatus()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        var versionBefore = quotation.Version;

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None));

        Assert.Equal("quotation.quotation.items_required", error.Code);
        Assert.Equal(QuotationStatus.Sent, quotation.Status);
        Assert.Equal(versionBefore, quotation.Version);
    }

    // US-10: "se bloquea una vez convertida a pedido". Converted queda de sólo lectura, igual que
    // Voided y Expired.
    [Fact]
    public void EditingAConvertedQuotationIsRejected()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);

        var addError = Assert.Throws<QuotationsDomainException>(() =>
            quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, 1000m, 0m, 0, AdvisorId, Now));
        Assert.Equal("quotation.quotation.not_editable", addError.Code);

        var updateError = Assert.Throws<QuotationsDomainException>(() =>
            quotation.UpdateDetails(null, null, null, QuotationParties.Empty, null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now));
        Assert.Equal("quotation.quotation.not_editable", updateError.Code);
    }

    [Fact]
    public void VoidRejectsAConvertedQuotation()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);

        var error = Assert.Throws<QuotationsDomainException>(() => quotation.Void(AdvisorId, Now));

        Assert.Equal("quotation.quotation.not_editable", error.Code);
        Assert.Equal(QuotationStatus.Converted, quotation.Status);
    }

    // Decisión del owner 2026-12-07: anular un pedido anula su cotización de origen. Es un camino
    // aparte de Void, que sigue rechazando una convertida (la prueba de arriba).
    [Fact]
    public void VoidForCancelledOrderVoidsAConvertedQuotation()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);
        var versionBefore = quotation.Version;
        var canceller = new MemberId(Guid.CreateVersion7());

        var voided = quotation.VoidForCancelledOrder(canceller, Now.AddHours(2));

        Assert.True(voided);
        Assert.Equal(QuotationStatus.Voided, quotation.Status);
        Assert.Equal(versionBefore + 1, quotation.Version);
        Assert.Equal(canceller, quotation.UpdatedBy);
        Assert.Equal(Now.AddHours(2), quotation.UpdatedAt);
    }

    // Las convertidas antes del 2026-09-13 quedaron en Sent, sin backfill.
    [Fact]
    public void VoidForCancelledOrderVoidsALegacySentQuotation()
    {
        var quotation = ConvertibleSentQuotation();

        var voided = quotation.VoidForCancelledOrder(AdvisorId, Now.AddHours(2));

        Assert.True(voided);
        Assert.Equal(QuotationStatus.Voided, quotation.Status);
    }

    [Fact]
    public void VoidForCancelledOrderWithoutMemberKeepsTheLastEditor()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);
        var lastEditor = quotation.UpdatedBy;

        var voided = quotation.VoidForCancelledOrder(voidedBy: null, Now.AddHours(2));

        Assert.True(voided);
        Assert.Equal(QuotationStatus.Voided, quotation.Status);
        Assert.Equal(lastEditor, quotation.UpdatedBy);
    }

    [Fact]
    public void VoidForCancelledOrderIsANoOpOnAVoidedQuotation()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.VoidForCancelledOrder(AdvisorId, Now.AddHours(1));
        var versionBefore = quotation.Version;

        var voided = quotation.VoidForCancelledOrder(AdvisorId, Now.AddHours(2));

        Assert.False(voided);
        Assert.Equal(QuotationStatus.Voided, quotation.Status);
        Assert.Equal(versionBefore, quotation.Version);
    }

    [Fact]
    public void VoidForCancelledOrderLeavesAnExpiredQuotationAlone()
    {
        var quotation = ConvertibleSentQuotation();
        MoveTo(quotation, QuotationStatus.Expired);
        var versionBefore = quotation.Version;

        var voided = quotation.VoidForCancelledOrder(AdvisorId, Now.AddDays(61));

        Assert.False(voided);
        Assert.Equal(QuotationStatus.Expired, quotation.Status);
        Assert.Equal(versionBefore, quotation.Version);
    }

    [Fact]
    public void VoidForCancelledOrderLeavesADraftAlone()
    {
        var quotation = NewQuotation();
        var versionBefore = quotation.Version;

        var voided = quotation.VoidForCancelledOrder(AdvisorId, Now.AddHours(1));

        Assert.False(voided);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Equal(versionBefore, quotation.Version);
    }

    // EnsureSendable es lo que SendQuotationHandler llama antes de firmar el PDF y de hablar con
    // WhatsApp: una convertida tiene que caerse ahí, antes de cualquier efecto externo.
    [Fact]
    public void SendingAConvertedQuotationIsRejected()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);

        var ensureError = Assert.Throws<QuotationsDomainException>(quotation.EnsureSendable);
        Assert.Equal("quotation.quotation.not_draft", ensureError.Code);

        var sendError = Assert.Throws<QuotationsDomainException>(() =>
            quotation.Send(AdvisorId, Now.AddHours(2), QuotationProductSnapshot.None));
        Assert.Equal("quotation.quotation.not_draft", sendError.Code);
    }

    [Fact]
    public void ExpireRejectsAConvertedQuotation()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);

        var error = Assert.Throws<QuotationsDomainException>(() => quotation.Expire(Now.AddDays(60)));

        Assert.Equal("quotation.quotation.not_sent", error.Code);
        Assert.Equal(QuotationStatus.Converted, quotation.Status);
    }

    /// <summary>Lleva una cotización ya enviada al estado pedido por el camino real de cada
    /// transición, sin tocar el estado a mano.</summary>
    private static void MoveTo(Quotation quotation, QuotationStatus status)
    {
        switch (status)
        {
            case QuotationStatus.Voided:
                quotation.Void(AdvisorId, Now);
                break;
            case QuotationStatus.Expired:
                quotation.Expire(Now.AddDays(60));
                break;
            case QuotationStatus.Converted:
                quotation.ConvertToOrder(AdvisorId, Now.AddHours(1), QuotationProductSnapshot.None);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, "No transition to that status.");
        }
    }

    // A pedido (2026-09), editar una enviada ya no la vuelve inconvertible: la vieja regla
    // exigia reenviarla antes de convertir para que el pedido heredara lo mismo que el cliente
    // vio, pero dejaba inconvertible a cualquier cotizacion que se corrigiera despues de
    // enviarse sin que nadie se lo pidiera. Sigue editable (US-10) y ahora tambien convertible
    // asi, sin reenviar.
    [Fact]
    public void CanBeConvertedToOrderStaysTrueAfterEditingASentQuotation()
    {
        var quotation = ConvertibleSentQuotation();
        Assert.True(quotation.CanBeConvertedToOrder);

        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 2, unitPrice: 50_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now.AddHours(1));

        Assert.True(quotation.HasChangesSinceSent);
        Assert.True(quotation.CanBeConvertedToOrder);
    }

    [Fact]
    public void EnsureConvertibleToOrderDoesNotThrowAfterEditingASentQuotation()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 2, unitPrice: 50_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now.AddHours(1));

        quotation.EnsureConvertibleToOrder();
    }

    [Fact]
    public void EnsureConvertibleToOrderRejectsAnIncompleteBillingParty()
    {
        var quotation = NewQuotation(
            billingAccount: BillingAccount,
            parties: new QuotationParties(
                new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit }, Shipping: null));
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(
            () => quotation.EnsureConvertibleToOrder());

        Assert.Equal("quotation.billing.party_incomplete", error.Code);
        Assert.False(quotation.CanBeConvertedToOrder);
    }

    [Fact]
    public void EnsureConvertibleToOrderRejectsAnIncompleteShippingParty()
    {
        var quotation = NewQuotation(
            billingAccount: BillingAccount,
            parties: new QuotationParties(
                Billing: null, new QuotationPartyDetails { Name = "Bodega Fontibon" }));
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(
            () => quotation.EnsureConvertibleToOrder());

        Assert.Equal("quotation.shipping.party_incomplete", error.Code);
        Assert.False(quotation.CanBeConvertedToOrder);
    }

    // Los seis campos, no menos: es el mismo umbral que exige el editor antes de dejar mandar
    // la cotizacion (quote-party-fields.tsx), y un pedido no puede heredar una direccion a
    // medio llenar.
    [Fact]
    public void EnsureConvertibleToOrderAcceptsACompleteOwnParty()
    {
        var completeParty = new QuotationPartyDetails
        {
            Name = "Sede administrativa",
            IdentificationNumber = "1020304050",
            IdentificationType = PartyIdentificationType.Nit,
            Phone = "3105550134",
            Email = "compras@sede.co",
            Address = "Calle 10 # 45-12",
            DepartmentId = Guid.CreateVersion7(),
            CityId = Guid.CreateVersion7(),
        };
        var quotation = NewQuotation(
            billingAccount: BillingAccount,
            parties: new QuotationParties(
                completeParty, completeParty,
                BillingVatSurplus: false));
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        quotation.EnsureConvertibleToOrder();

        Assert.True(quotation.CanBeConvertedToOrder);
    }

    // Con datos propios de facturacion nadie mas dice si hay retencion/excedente de IVA: null
    // es "todavia no se contesto", y eso deja el pedido bloqueado aunque la parte este completa.
    [Fact]
    public void EnsureConvertibleToOrderRejectsAnOwnBillingPartyWithoutATaxProfileAnswer()
    {
        var completeParty = new QuotationPartyDetails
        {
            Name = "Sede administrativa",
            IdentificationNumber = "1020304050",
            IdentificationType = PartyIdentificationType.Nit,
            Phone = "3105550134",
            Email = "compras@sede.co",
            Address = "Calle 10 # 45-12",
            DepartmentId = Guid.CreateVersion7(),
            CityId = Guid.CreateVersion7(),
        };
        var quotation = NewQuotation(
            billingAccount: BillingAccount,
            parties: new QuotationParties(completeParty, completeParty));
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);

        var exception = Assert.Throws<QuotationsDomainException>(quotation.EnsureConvertibleToOrder);

        Assert.Equal("quotation.billing.tax_profile_required", exception.Code);
        Assert.False(quotation.CanBeConvertedToOrder);
    }

    // Facturar a otra persona exige su documento: sin él no se puede facturar (pedido del
    // owner, 2026-09-26). La regla es de escritura — ver la prueba de la fila vieja más abajo.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateRejectsABillingPartyWithANameButNoIdentificationNumber(string? number)
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewQuotation(parties: new QuotationParties(
                new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = number },
                Shipping: null)));

        Assert.Equal("quotation.billing.identification_required", error.Code);
    }

    // UpdateDetails no lo exige por su cuenta: el cálculo previo aplica el mismo cuerpo mientras
    // la persona todavía está escribiendo, y un 422 a mitad de camino no le sirve a nadie. Quien lo
    // exige al guardar es EnsureBillingIdentified, que el guardado llama antes de persistir.
    [Fact]
    public void UpdateDetailsLeavesTheIdentificationCheckToEnsureBillingIdentified()
    {
        var quotation = NewQuotation();

        quotation.UpdateDetails(
            ValidUntil, "Efectivo", null,
            new QuotationParties(
                new QuotationPartyDetails { Name = "Sede administrativa" }, Shipping: null),
            null, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.Equal("Sede administrativa", quotation.Billing?.Name);
        var error = Assert.Throws<QuotationsDomainException>(quotation.EnsureBillingIdentified);
        Assert.Equal("quotation.billing.identification_required", error.Code);
    }

    [Fact]
    public void EnsureBillingIdentifiedAcceptsABillingPartyWithItsNumberOrWithoutAName()
    {
        NewQuotation(parties: new QuotationParties(
            new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "1020304050", IdentificationType = PartyIdentificationType.Nit },
            Shipping: null)).EnsureBillingIdentified();
        NewQuotation(parties: new QuotationParties(
            new QuotationPartyDetails { Phone = "3105550134" }, Shipping: null)).EnsureBillingIdentified();
        NewQuotation().EnsureBillingIdentified();
    }

    // Enviar también lo exige: el frontend cuenta con el mismo código en las dos transiciones, y
    // una cotización que llega al cliente con un nombre de facturación sin documento es una que
    // después no se va a poder facturar tal como se le mandó.
    [Fact]
    public void SendRejectsABillingPartyWithANameButNoIdentification()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.UpdateDetails(
            ValidUntil, "Efectivo", null,
            new QuotationParties(
                new QuotationPartyDetails { Name = "Sede administrativa" }, Shipping: null),
            BillingAccount, null, isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);
        var versionBefore = quotation.Version;

        var error = Assert.Throws<QuotationsDomainException>(() => quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None));

        Assert.Equal("quotation.billing.identification_required", error.Code);
        Assert.Equal(QuotationStatus.Draft, quotation.Status);
        Assert.Equal(versionBefore, quotation.Version);
    }

    // Sin nombre propio la factura sigue saliendo a nombre del cliente, con su documento: la
    // parte sólo cambia otros datos (teléfono, dirección) y no hay a quién pedirle el número.
    [Fact]
    public void CreateAcceptsABillingPartyWithoutANameAndWithoutIdentification()
    {
        var quotation = NewQuotation(parties: new QuotationParties(
            new QuotationPartyDetails { Phone = "3105550134" }, Shipping: null));

        Assert.NotNull(quotation.Billing);
        Assert.Null(quotation.Billing.IdentificationNumber);
    }

    [Fact]
    public void CreateTrimsTheBillingPartyIdentificationNumber()
    {
        var quotation = NewQuotation(parties: new QuotationParties(
            new QuotationPartyDetails { Name = "Sede administrativa", IdentificationNumber = "  1020304050  ", IdentificationType = PartyIdentificationType.Nit },
            Shipping: null));

        Assert.Equal("1020304050", quotation.Billing?.IdentificationNumber);
    }

    [Fact]
    public void CreateRejectsABillingPartyIdentificationNumberLongerThanTheCustomersOne()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewQuotation(parties: new QuotationParties(
                new QuotationPartyDetails
                {
                    Name = "Sede administrativa",
                    IdentificationNumber = new string('9', QuotationPartyDetails.IdentificationNumberMaxLength + 1),
                },
                Shipping: null)));

        Assert.Equal("quotation.party.identification_number_too_long", error.Code);
    }

    // A quién se le entrega no se le factura: el número no tiene lugar en la parte de entrega y se
    // descarta, igual que la parte de entrega entera con recoger en tienda.
    [Fact]
    public void CreateIgnoresAnIdentificationNumberOnTheShippingParty()
    {
        var quotation = NewQuotation(parties: new QuotationParties(
            Billing: null,
            new QuotationPartyDetails
            {
                Name = "Bodega Fontibon",
                IdentificationNumber = new string('9', QuotationPartyDetails.IdentificationNumberMaxLength + 1),
            }));

        Assert.Equal("Bodega Fontibon", quotation.Shipping?.Name);
        Assert.Null(quotation.Shipping?.IdentificationNumber);
    }

    // Una fila guardada antes de la columna tiene nombre y no número. Leerla no rompe, pero sin
    // el número no se puede facturar, así que no puede convertirse en pedido.
    [Fact]
    public void EnsureConvertibleToOrderRejectsALegacyBillingPartyWithANameButNoIdentification()
    {
        var completeParty = new QuotationPartyDetails
        {
            Name = "Sede administrativa",
            IdentificationNumber = "1020304050",
            IdentificationType = PartyIdentificationType.Nit,
            Phone = "3105550134",
            Email = "compras@sede.co",
            Address = "Calle 10 # 45-12",
            DepartmentId = Guid.CreateVersion7(),
            CityId = Guid.CreateVersion7(),
        };
        var quotation = NewQuotation(
            billingAccount: BillingAccount,
            parties: new QuotationParties(
                completeParty, Shipping: null,
                BillingVatSurplus: false));
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        SimulateRowSavedBeforeTheIdentificationColumn(quotation.Billing!);

        var error = Assert.Throws<QuotationsDomainException>(quotation.EnsureConvertibleToOrder);

        Assert.Equal("quotation.billing.identification_required", error.Code);
        Assert.False(quotation.CanBeConvertedToOrder);
    }

    // EF materializa por el constructor privado sin pasar por Apply: así llega una fila vieja.
    private static void SimulateRowSavedBeforeTheIdentificationColumn(QuotationParty party) =>
        typeof(QuotationParty)
            .GetProperty(nameof(QuotationParty.IdentificationNumber))!
            .SetValue(party, null);

    // Spec 2026-10-26: el tipo de persona y el de documento viajan con la parte de facturación.
    [Fact]
    public void ABillingPartyKeepsPersonTypeAndIdentificationType()
    {
        var quotation = NewQuotation(parties: new QuotationParties(
            new QuotationPartyDetails
            {
                Name = "Sede administrativa",
                IdentificationNumber = "9001234561",
                PersonType = PartyPersonType.Juridica,
                IdentificationType = PartyIdentificationType.Nit,
            },
            Shipping: null));

        Assert.Equal(PartyPersonType.Juridica, quotation.Billing?.PersonType);
        Assert.Equal(PartyIdentificationType.Nit, quotation.Billing?.IdentificationType);
    }

    [Fact]
    public void AShippingPartyNeverKeepsPersonTypeOrIdentificationType()
    {
        var quotation = NewQuotation(parties: new QuotationParties(
            Billing: null,
            new QuotationPartyDetails
            {
                Name = "Bodega Fontibon",
                PersonType = PartyPersonType.Natural,
                IdentificationType = PartyIdentificationType.Cc,
            }));

        Assert.Null(quotation.Shipping?.PersonType);
        Assert.Null(quotation.Shipping?.IdentificationType);
    }

    // Una fila con número pero sin tipo de documento (guardada antes de la columna) se lee, pero
    // no avanza: mismo código que la falta del número.
    [Fact]
    public void ABillingRowWithANumberButNoIdentificationTypeIsNotIdentified()
    {
        var completeParty = new QuotationPartyDetails
        {
            Name = "Sede administrativa",
            IdentificationNumber = "1020304050",
            IdentificationType = PartyIdentificationType.Nit,
            Phone = "3105550134",
            Email = "compras@sede.co",
            Address = "Calle 10 # 45-12",
            DepartmentId = Guid.CreateVersion7(),
            CityId = Guid.CreateVersion7(),
        };
        var quotation = NewQuotation(
            billingAccount: BillingAccount,
            parties: new QuotationParties(
                completeParty, Shipping: null,
                BillingVatSurplus: false));
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        typeof(QuotationParty)
            .GetProperty(nameof(QuotationParty.IdentificationType))!
            .SetValue(quotation.Billing, null);

        Assert.Equal("quotation.billing.identification_required",
            Assert.Throws<QuotationsDomainException>(quotation.EnsureBillingIdentified).Code);
        Assert.Equal("quotation.billing.identification_required",
            Assert.Throws<QuotationsDomainException>(quotation.EnsureSendable).Code);
        Assert.Equal("quotation.billing.identification_required",
            Assert.Throws<QuotationsDomainException>(quotation.EnsureConvertibleToOrder).Code);
    }

    // Spec 2026-10-15 §4.4: convertir es copiar; la cotización Converted queda congelada como el
    // documento que el cliente vio. Editar el pedido pendiente se hace sobre el pedido.
    [Fact]
    public void AConvertedQuotationRejectsEveryEdit()
    {
        var quotation = ConvertibleSentQuotation();
        quotation.ConvertToOrder(AdvisorId, Now, QuotationProductSnapshot.None);
        var item = quotation.Items.First();

        Assert.Equal("quotation.quotation.not_editable",
            Assert.Throws<QuotationsDomainException>(() => quotation.UpdateItemQuantity(item.Id, 5m, 0m, 19, AdvisorId, Now)).Code);
        Assert.Equal("quotation.quotation.not_editable",
            Assert.Throws<QuotationsDomainException>(() => quotation.RemoveItem(item.Id, AdvisorId, Now)).Code);
        Assert.Equal("quotation.quotation.not_editable",
            Assert.Throws<QuotationsDomainException>(() => quotation.SetIsRetail(true, AdvisorId, Now)).Code);
        Assert.Equal("quotation.quotation.not_editable",
            Assert.Throws<QuotationsDomainException>(() => quotation.AddItem(
                QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 1_000m, 0m, 19, AdvisorId, Now)).Code);
    }

    /// <summary>Enviada y con los cuatro datos que el pedido hereda: productos, vigencia, forma
    /// de pago y cuenta de cobro.</summary>
    private static Quotation ConvertibleSentQuotation()
    {
        var quotation = NewQuotation(billingAccount: BillingAccount);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity: 1, unitPrice: 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        return quotation;
    }

    // ---- Recalculo global de descuentos (2026-09-21) ----
    //
    // La agrupacion y la compuerta de compra minima se resuelven mirando la cotizacion entera, no
    // linea por linea, asi que la aplicacion necesita poder reescribir el descuento de todas las
    // lineas de una sola vez. No es una edicion: no toca la version ni el autor, y por eso
    // tampoco pasa por EnsureEditable.
    [Fact]
    public void ApplyGroupDiscountsRewritesEveryItemDiscountAndRecalculates()
    {
        var quotation = NewQuotation();
        var first = QuotationItemId.New();
        var second = QuotationItemId.New();

        quotation.AddItem(first, Guid.NewGuid(), Guid.NewGuid(), 3m, 10_000m, 0m, 19, AdvisorId, Now);
        quotation.AddItem(second, Guid.NewGuid(), Guid.NewGuid(), 3m, 20_000m, 0m, 19, AdvisorId, Now);

        var versionBefore = quotation.Version;

        quotation.ApplyGroupDiscounts(
            new Dictionary<QuotationItemId, QuotationItemDiscount>
            {
                [first] = new(5m, QuotationDiscountOrigin.Group),
                [second] = new(5m, QuotationDiscountOrigin.Group)
            },
            Now);

        Assert.Equal(5m, quotation.Items.Single(item => item.Id == first).DiscountPercentage);
        Assert.Equal(5m, quotation.Items.Single(item => item.Id == second).DiscountPercentage);

        // 3 x 10.000 + 3 x 20.000 = 90.000, menos 5% = 85.500, IVA adentro.
        Assert.Equal(85_500m, quotation.Total);
        Assert.Equal(3_781.51m, quotation.DiscountAmount); // sin IVA: 4.500 con IVA
        Assert.Equal(versionBefore, quotation.Version);
    }

    // La compuerta de compra minima devuelve descuentos a 0, asi que el camino de vuelta tiene que
    // existir y rehacer los totales igual de bien.
    [Fact]
    public void ApplyGroupDiscountsCanTakeADiscountBackToZero()
    {
        var quotation = NewQuotation();
        var item = QuotationItemId.New();

        quotation.AddItem(item, Guid.NewGuid(), Guid.NewGuid(), 3m, 10_000m, 5m, 19, AdvisorId, Now);
        Assert.Equal(1_260.50m, quotation.DiscountAmount); // sin IVA: 1.500 con IVA

        quotation.ApplyGroupDiscounts(
            new Dictionary<QuotationItemId, QuotationItemDiscount>
            {
                [item] = new(0m, QuotationDiscountOrigin.Own)
            },
            Now);

        Assert.Equal(0m, quotation.Items.Single().DiscountPercentage);
        Assert.Equal(0m, quotation.DiscountAmount);
        Assert.Equal(30_000m, quotation.Total);
    }

    // Una linea que no viene en el diccionario se queda como estaba: el recalculo manda lo que
    // resolvio, y lo que no menciona no se toca.
    [Fact]
    public void ApplyGroupDiscountsLeavesUnmentionedItemsAlone()
    {
        var quotation = NewQuotation();
        var mentioned = QuotationItemId.New();
        var untouched = QuotationItemId.New();

        quotation.AddItem(mentioned, Guid.NewGuid(), Guid.NewGuid(), 3m, 10_000m, 0m, 19, AdvisorId, Now);
        quotation.AddItem(untouched, Guid.NewGuid(), Guid.NewGuid(), 3m, 10_000m, 7m, 19, AdvisorId, Now);

        quotation.ApplyGroupDiscounts(
            new Dictionary<QuotationItemId, QuotationItemDiscount>
            {
                [mentioned] = new(5m, QuotationDiscountOrigin.Group)
            },
            Now);

        Assert.Equal(5m, quotation.Items.Single(item => item.Id == mentioned).DiscountPercentage);
        Assert.Equal(7m, quotation.Items.Single(item => item.Id == untouched).DiscountPercentage);
    }

    // ---- Cotizaciones de proyecto (spec 2026-11-26) ----
    //
    // Una cotización `Project` lleva un alcance y una sola línea, la del servicio, con precio = total. La arma el
    // agregado: nadie agrega ni edita líneas a mano.

    private static readonly ProjectServiceLine Service =
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), 19, ProductKind.Service, SalesUnit.Hour);

    private static Quotation NewProjectQuotation(QuotationBillingAccount? billingAccount = null) =>
        NewQuotation(billingAccount: billingAccount ?? BillingAccount, kind: QuotationKind.Project);

    private static ProjectScope GlobalScope(Guid? serviceVariantId, decimal? price) =>
        ProjectScope.Create(
            serviceVariantId, ProjectPricingMode.Global, price, [],
            [new ProjectItem(Guid.CreateVersion7(), "Soporte durante el lanzamiento")]);

    private static ProjectScope PerPhaseScope(Guid? serviceVariantId, params decimal?[] prices) =>
        ProjectScope.Create(
            serviceVariantId, ProjectPricingMode.PerPhase, null,
            [.. prices.Select(price => new ProjectPhase(
                Guid.CreateVersion7(), "Descubrimiento", price,
                [new ProjectItem(Guid.CreateVersion7(), "Talleres con el equipo de ventas")]))],
            []);

    [Fact]
    public void AQuotationIsStandardWithoutAScopeByDefault()
    {
        var quotation = NewQuotation();

        Assert.Equal(QuotationKind.Standard, quotation.Kind);
        Assert.Null(quotation.ProjectScope);
        Assert.Null(quotation.ProjectPricingMode);
    }

    [Fact]
    public void AProjectQuotationStartsWithAnEmptyScopeAndNoLines()
    {
        var quotation = NewProjectQuotation();

        Assert.Equal(QuotationKind.Project, quotation.Kind);
        Assert.Equal(ProjectScope.Empty, quotation.ProjectScope);
        Assert.Equal(ProjectPricingMode.Global, quotation.ProjectPricingMode);
        Assert.Empty(quotation.Items);
        Assert.Equal(1, quotation.Version);
    }

    [Fact]
    public void ReplacingTheScopeWithAServiceLeavesOneLineAtTheTotal()
    {
        var quotation = NewProjectQuotation();
        var scope = PerPhaseScope(Service.VariantId, 600m, 400m);

        quotation.ReplaceProjectScope(scope, Service, AdvisorId, Now.AddMinutes(1));

        Assert.Equal(scope, quotation.ProjectScope);
        Assert.Equal(ProjectPricingMode.PerPhase, quotation.ProjectPricingMode);
        var line = Assert.Single(quotation.Items);
        Assert.Equal(Service.VariantId, line.VariantId);
        Assert.Equal(Service.ProductId, line.ProductId);
        Assert.Equal(1m, line.Quantity);
        Assert.Equal(1000m, line.UnitPrice);
        Assert.Equal(0m, line.DiscountPercentage);
        Assert.Equal(19, line.TaxPercentage);
        Assert.Equal(ProductKind.Service, line.Kind);
        Assert.Equal(SalesUnit.Hour, line.SalesUnit);
        Assert.Equal(1, line.Position);
        Assert.Equal(1000m, quotation.Total);
        Assert.Equal(2, quotation.Version);
        Assert.Equal(AdvisorId, quotation.UpdatedBy);
        Assert.Equal(Now.AddMinutes(1), quotation.UpdatedAt);
    }

    [Fact]
    public void ChangingTheServiceSwapsTheLine()
    {
        var quotation = NewProjectQuotation();
        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1000m), Service, AdvisorId, Now);
        var oldLine = quotation.Items.Single().Id;
        var other = new ProjectServiceLine(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 5, ProductKind.Service, SalesUnit.Month);
        var version = quotation.Version;

        quotation.ReplaceProjectScope(GlobalScope(other.VariantId, 1000m), other, AdvisorId, Now.AddMinutes(1));

        var line = Assert.Single(quotation.Items);
        Assert.NotEqual(oldLine, line.Id);
        Assert.Equal(other.VariantId, line.VariantId);
        Assert.Equal(5, line.TaxPercentage);
        Assert.Equal(1, line.Position);
        Assert.Equal(version + 1, quotation.Version);
    }

    [Fact]
    public void KeepingTheServiceOnlyChangesThePrice()
    {
        var quotation = NewProjectQuotation();
        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1000m), Service, AdvisorId, Now);
        var lineId = quotation.Items.Single().Id;
        var version = quotation.Version;

        // Sin volver a consultar el catálogo: el servicio no cambió.
        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 2500m), null, AdvisorId, Now.AddMinutes(1));

        var line = Assert.Single(quotation.Items);
        Assert.Equal(lineId, line.Id);
        Assert.Equal(2500m, line.UnitPrice);
        Assert.Equal(19, line.TaxPercentage);
        Assert.Equal(2500m, quotation.Total);
        Assert.Equal(version + 1, quotation.Version);
    }

    [Fact]
    public void ReplacingTheScopeWithTheSameContentDoesNotTouchTheQuotation()
    {
        var quotation = NewProjectQuotation();
        var scope = GlobalScope(Service.VariantId, 1000m);
        quotation.ReplaceProjectScope(scope, Service, AdvisorId, Now);
        var version = quotation.Version;

        quotation.ReplaceProjectScope(scope with { }, null, AdvisorId, Now.AddMinutes(1));

        Assert.Equal(version, quotation.Version);
        Assert.Equal(Now, quotation.UpdatedAt);
    }

    [Fact]
    public void NoServiceMeansNoLineAndNoTotalMeansPriceZero()
    {
        var quotation = NewProjectQuotation();
        quotation.ReplaceProjectScope(GlobalScope(null, 1000m), null, AdvisorId, Now);
        Assert.Empty(quotation.Items);
        Assert.Equal(0m, quotation.Total);

        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, null), Service, AdvisorId, Now);
        Assert.Equal(0m, Assert.Single(quotation.Items).UnitPrice);

        quotation.ReplaceProjectScope(GlobalScope(null, null), null, AdvisorId, Now);
        Assert.Empty(quotation.Items);
    }

    [Fact]
    public void PhasePricesAreRoundedWithTheDocumentRule()
    {
        var quotation = NewProjectQuotation();

        quotation.ReplaceProjectScope(PerPhaseScope(Service.VariantId, 100.4m, 200.4m), Service, AdvisorId, Now);

        Assert.Equal([100m, 200m], quotation.ProjectScope!.Phases.Select(phase => phase.Price!.Value));
        Assert.Equal(300m, quotation.Items.Single().UnitPrice);
    }

    // P8: la línea es la suma de las fases ya redondeadas, también cuando cambia la regla sin tocar el alcance.
    [Fact]
    public void ChangingTheRoundingRuleKeepsTheProjectLineAtTheSumOfItsPhases()
    {
        var quotation = NewProjectQuotation(BillingAccountIn("USD"));
        quotation.ReplaceProjectScope(PerPhaseScope(Service.VariantId, 100.4m, 200.4m), Service, AdvisorId, Now);
        var version = quotation.Version;

        quotation.UsePriceRounding(new PriceRounding(0, PriceRoundingMode.Nearest), Now.AddMinutes(1));

        Assert.Equal([100m, 200m], quotation.ProjectScope!.Phases.Select(phase => phase.Price!.Value));
        Assert.Equal(300m, quotation.Items.Single().UnitPrice);
        Assert.Equal(300m, quotation.Total);
        Assert.Equal(version, quotation.Version);
    }

    [Fact]
    public void ReplacingTheScopeNeedsTheNewServiceLine()
    {
        var quotation = NewProjectQuotation();
        var other = new ProjectServiceLine(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 19, ProductKind.Service, SalesUnit.Unit);

        Assert.Throws<InvalidOperationException>(
            () => quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1m), null, AdvisorId, Now));
        Assert.Throws<InvalidOperationException>(
            () => quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1m), other, AdvisorId, Now));
        Assert.Equal(ProjectScope.Empty, quotation.ProjectScope);
        Assert.Empty(quotation.Items);
    }

    [Fact]
    public void AStandardQuotationHasNoProjectScope() =>
        Assert.Throws<InvalidOperationException>(
            () => NewQuotation().ReplaceProjectScope(GlobalScope(null, null), null, AdvisorId, Now));

    [Fact]
    public void ReplacingTheScopeNeedsAnEditableQuotation()
    {
        var quotation = NewProjectQuotation();
        quotation.Void(AdvisorId, Now);

        var error = Assert.Throws<QuotationsDomainException>(
            () => quotation.ReplaceProjectScope(GlobalScope(null, null), null, AdvisorId, Now));

        Assert.Equal("quotation.quotation.not_editable", error.Code);
    }

    [Fact]
    public void ManualLinesAreRejectedOnAProject()
    {
        var quotation = NewProjectQuotation();
        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1000m), Service, AdvisorId, Now);
        var line = quotation.Items.Single().Id;

        var add = Assert.Throws<QuotationsDomainException>(() => quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 1m, 0m, 19, AdvisorId, Now));
        var update = Assert.Throws<QuotationsDomainException>(
            () => quotation.UpdateItemQuantity(line, 2m, 0m, 19, AdvisorId, Now));
        var remove = Assert.Throws<QuotationsDomainException>(() => quotation.RemoveItem(line, AdvisorId, Now));

        Assert.All(
            [add, update, remove],
            error => Assert.Equal("quotation.project.items_not_allowed", error.Code));
        Assert.Equal(1m, Assert.Single(quotation.Items).Quantity);
    }

    // Review Focus 1: cambiar de moneda no pide precios al catálogo; lo escrito en la moneda vieja se borra.
    [Fact]
    public void AProjectChangingCurrencyClearsItsPricesWithoutTheCatalog()
    {
        var quotation = NewProjectQuotation(BillingAccountIn("COP"));
        quotation.ReplaceProjectScope(PerPhaseScope(Service.VariantId, 600m, 400m), Service, AdvisorId, Now);
        var line = quotation.Items.Single().Id;

        quotation.UpdateDetails(
            null, null, null, QuotationParties.Empty, billingAccount: BillingAccountIn("USD"), repricing: null,
            isRetail: false, globalScaleFloor: null, MunicipalContext.None, AdvisorId, Now);

        Assert.Equal("USD", quotation.Currency);
        Assert.Null(quotation.ProjectScope!.Total);
        Assert.False(quotation.ProjectScope.HasPrices);
        Assert.Equal(2, quotation.ProjectScope.Phases.Count);
        Assert.Equal(line, Assert.Single(quotation.Items).Id);
        Assert.Equal(0m, quotation.Items.Single().UnitPrice);
        Assert.Equal(0m, quotation.Total);
    }

    [Fact]
    public void AProjectNeverRequiresShipping()
    {
        var quotation = NewProjectQuotation();
        Assert.False(quotation.RequiresShipping);

        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1000m), Service, AdvisorId, Now);

        Assert.False(quotation.RequiresShipping);
    }

    // Sin alcance guardado, o completo pero sin su línea, tampoco está completo: lo que se envía y se convierte es la
    // línea del servicio. Ningún método del agregado deja esos estados; llegan por la base.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProjectWithoutItsScopeOrItsLineIsIncomplete(bool withoutScope)
    {
        var quotation = NewProjectQuotation();
        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1000m), Service, AdvisorId, Now);
        Assert.True(quotation.CanBeConvertedToOrder);
        if (withoutScope)
        {
            typeof(Quotation).GetProperty(nameof(Quotation.ProjectScope))!.SetValue(quotation, null);
        }
        else
        {
            ((List<QuotationItem>)quotation.Items).Clear();
        }

        var send = Assert.Throws<QuotationsDomainException>(quotation.EnsureSendable);
        var convert = Assert.Throws<QuotationsDomainException>(quotation.EnsureConvertibleToOrder);

        Assert.Equal("quotation.project.incomplete", send.Code);
        Assert.Equal("quotation.project.incomplete", convert.Code);
        Assert.False(quotation.CanBeConvertedToOrder);
    }

    [Fact]
    public void SendingOrConvertingAnIncompleteProjectSaysIncomplete()
    {
        var quotation = NewProjectQuotation();

        // Sin servicio no hay líneas: el motivo es el proyecto, no «sin productos».
        Assert.Equal(
            "quotation.project.incomplete",
            Assert.Throws<QuotationsDomainException>(quotation.EnsureConvertibleToOrder).Code);
        Assert.Equal(
            "quotation.project.incomplete",
            Assert.Throws<QuotationsDomainException>(quotation.EnsureSendable).Code);
        Assert.False(quotation.CanBeConvertedToOrder);

        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, null), Service, AdvisorId, Now);

        Assert.Equal(
            "quotation.project.incomplete",
            Assert.Throws<QuotationsDomainException>(quotation.EnsureSendable).Code);
        Assert.Equal(
            "quotation.project.incomplete",
            Assert.Throws<QuotationsDomainException>(quotation.EnsureConvertibleToOrder).Code);
        Assert.False(quotation.CanBeConvertedToOrder);

        quotation.ReplaceProjectScope(GlobalScope(Service.VariantId, 1000m), null, AdvisorId, Now);

        quotation.EnsureSendable();
        quotation.EnsureConvertibleToOrder();
        Assert.True(quotation.CanBeConvertedToOrder);
    }
}
