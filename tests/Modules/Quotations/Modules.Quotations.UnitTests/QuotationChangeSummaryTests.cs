using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El historial tiene que decir la verdad sobre la entrega. Pasar a "recoger en tienda" borra la
/// parte de envio, y sin un caso propio eso se leia como "envio (vuelve a los datos del
/// cliente)": justo lo contrario de lo que paso.
/// </summary>
public sealed class QuotationChangeSummaryTests
{
    private static readonly HistoryFormat Colombian = HistoryFormat.Colombian;

    private static QuotationHeaderSnapshot Snapshot(
        string? shipping,
        bool isStorePickup,
        string? billing = null,
        bool billsToFinalConsumer = false,
        IReadOnlyList<Guid>? billingWithholdingTaxRateIds = null,
        bool? billingVatSurplus = null) => new(
        ValidUntil: new DateOnly(2026, 9, 30),
        PaymentMethod: "Efectivo",
        Notes: null,
        Billing: billing,
        Shipping: shipping,
        BillingAccount: null,
        Currency: "COP",
        IsStorePickup: isStorePickup,
        BillsToFinalConsumer: billsToFinalConsumer,
        BillingWithholdingTaxRateIds: billingWithholdingTaxRateIds ?? [],
        BillingVatSurplus: billingVatSurplus);

    // Spec 901 §3.5: el historial dice sólo lo que cambió, en orden.
    [Theory]
    [InlineData(true, false, false, "ahora tiene excedente de IVA.")]
    [InlineData(false, false, false, "ya no tiene excedente de IVA.")]
    [InlineData(null, true, false, "se agregó Retefuente compras.")]
    [InlineData(null, false, true, "se quitó ReteICA Bogotá.")]
    [InlineData(true, true, true, "ahora tiene excedente de IVA; se agregó Retefuente compras; se quitó ReteICA Bogotá.")]
    public void CustomerTaxDataSyncedNamesOnlyWhatChanged(bool? vatSurplus, bool adds, bool removes, string expected)
    {
        var sync = new CustomerTaxSync(
            vatSurplus,
            adds ? [TestWithholdings.Rate("Retefuente compras", "Retefuente", 2.5m)] : [],
            removes ? [TestWithholdings.Rate("ReteICA Bogotá", "ReteICA", 0.966m)] : []);

        Assert.Equal(
            "Se actualizó con los datos tributarios vigentes del cliente: " + expected,
            QuotationChangeSummary.CustomerTaxDataSynced(sync, Colombian));
    }

    [Fact]
    public void CustomerTaxDataSyncedNamesTheDiscardedPercentage()
    {
        var removed = TestWithholdings.Rate("ReteICA Bogotá", "ReteICA", 0.966m) with { Percentage = 0.5m };

        Assert.Equal(
            "Se actualizó con los datos tributarios vigentes del cliente: se quitó ReteICA Bogotá (se descartó la tarifa editada: "
                + Colombian.Percentage(0.5m) + ").",
            QuotationChangeSummary.CustomerTaxDataSynced(new CustomerTaxSync(null, [], [removed]), Colombian));
    }

    // Spec 794: el historial de la copia dice de cuál salió.
    [Fact]
    public void ADuplicatedQuotationNamesItsSource()
    {
        Assert.Equal(
            "Cotización creada duplicando QUO-2026-0001, para Ferretería El Tornillo, en COP.",
            QuotationChangeSummary.ProjectDuplicated("QUO-2026-0001", "Ferretería El Tornillo", "COP"));
        Assert.Equal(
            "Cotización creada duplicando QUO-2026-0001, en COP.",
            QuotationChangeSummary.ProjectDuplicated("QUO-2026-0001", null, "COP"));
    }

    // Decisión del owner 2026-12-07: el historial dice qué pedido arrastró la anulación.
    [Fact]
    public void VoidedByOrderCancellationNamesTheOrder() =>
        Assert.Equal(
            "Anulada: se anuló el pedido PED-2026-0007.",
            QuotationChangeSummary.VoidedByOrderCancellation("PED-2026-0007"));

    // Spec 792: lo que escribe el cliente va entero al historial, sin el recorte de 500 de los demás resúmenes.
    [Fact]
    public void TheTextOfTheClientIsNeverCut()
    {
        var text = new string('a', 1999) + "z";

        foreach (var summary in new[]
                 {
                     QuotationChangeSummary.ClientChangesRequested(text), QuotationChangeSummary.ClientRejected(text)
                 })
        {
            Assert.EndsWith(text, summary, StringComparison.Ordinal);
            Assert.True(summary.Length <= QuotationHistoryEntry.DetailsMaxLength, $"{summary.Length}");
        }

        Assert.Equal("El cliente pidió cambios: Menos", QuotationChangeSummary.ClientChangesRequested("Menos"));
        Assert.Equal("El cliente rechazó la cotización: Muy caro", QuotationChangeSummary.ClientRejected("Muy caro"));
        Assert.Equal("El cliente rechazó la cotización.", QuotationChangeSummary.ClientRejected(null));
    }

    [Fact]
    public void TurningStorePickupOnSaysSoInsteadOfGoingBackToTheCustomer()
    {
        var summary = QuotationChangeSummary.HeaderChanged(
            Snapshot("Bodega|||Zona Franca||", isStorePickup: false),
            Snapshot(null, isStorePickup: true),
            Colombian);

        Assert.NotNull(summary);
        Assert.Contains("recoger en tienda", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("vuelve a los datos del cliente", summary, StringComparison.Ordinal);
    }

    // Sin partes de por medio el cambio igual es un cambio: sin este caso, prender el switch
    // no dejaba fila en el historial.
    [Fact]
    public void TurningStorePickupOffIsAHeaderChange()
    {
        var summary = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, isStorePickup: true),
            Snapshot(null, isStorePickup: false),
            Colombian);

        Assert.NotNull(summary);
        Assert.Contains("envío", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void NothingChangedStillWritesNothing()
    {
        var summary = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, isStorePickup: true),
            Snapshot(null, isStorePickup: true),
            Colombian);

        Assert.Null(summary);
    }

    // Marcar consumidor final borra la parte de facturacion propia si la habia. Contado por
    // AppendParty eso diria "vuelve a los datos del cliente", que es justo lo que no pasa: la
    // factura sale a otro nombre.
    [Fact]
    public void TurningFinalConsumerOnSaysSoInsteadOfGoingBackToTheCustomer()
    {
        var summary = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, isStorePickup: false, billing: "Sede administrativa|||Carrera 7||"),
            Snapshot(null, isStorePickup: false, billsToFinalConsumer: true),
            Colombian);

        Assert.Equal("Editó facturación (consumidor final).", summary);
    }

    // Sin partes de por medio el cambio igual es un cambio: sin este caso, desmarcar el check
    // no dejaba fila en el historial.
    [Fact]
    public void TurningFinalConsumerOffBackToTheCustomerIsAHeaderChange()
    {
        var summary = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, isStorePickup: false, billsToFinalConsumer: true),
            Snapshot(null, isStorePickup: false),
            Colombian);

        Assert.Equal("Editó facturación (vuelve a los datos del cliente).", summary);
    }

    [Fact]
    public void TurningFinalConsumerOffToOwnDataSaysOwnData()
    {
        var summary = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, isStorePickup: false, billsToFinalConsumer: true),
            Snapshot(null, isStorePickup: false, billing: "Sede administrativa|||Carrera 7||"),
            Colombian);

        Assert.Equal("Editó facturación (ahora con datos propios).", summary);
    }

    // El texto es en español neutro con tuteo, nunca voseo: "Revisa", no "Revisá".
    [Fact]
    public void SendFailedByRecipientTellsAdvisorToCheckContactDataInNeutralSpanish()
    {
        var summary = QuotationChangeSummary.SendFailed(QuotationSendStage.Recipient);

        Assert.Equal(
            "No se pudo enviar la cotización: el cliente no tiene un número de WhatsApp " +
            "válido. Revisa sus datos de contacto.",
            summary);
    }

    // Idem: el mensaje sí salió, pero registrarlo falló. Tuteo, nunca voseo.
    [Fact]
    public void SendFailedByPersistenceTellsAdvisorToCheckWithCustomerInNeutralSpanish()
    {
        var summary = QuotationChangeSummary.SendFailed(QuotationSendStage.Persistence);

        Assert.Equal(
            "No se pudo enviar la cotización: el mensaje salió pero no pudimos registrar " +
            "el envío. Revisa con el cliente antes de reintentar.",
            summary);
    }

    // "Pedido" es masculino (spec 2026-09-14, D7). El sujeto sigue siendo la cotización, por eso
    // "Convertida".
    [Fact]
    public void ConvertingNamesTheOrderInMasculine() =>
        Assert.Equal(
            "Convertida en el pedido PED-2026-0001.",
            QuotationChangeSummary.ConvertedToOrder("PED-2026-0001"));
    // El piso global viaja con el encabezado desde que se persiste con "Guardar cambios". Si el
    // historial no lo cuenta, un guardado que solo cambia el piso no deja rastro -- y el endpoint
    // que se borro si lo dejaba.
    [Fact]
    public void ChoosingAGlobalScaleFloorIsReported()
    {
        var before = Snapshot(null, isStorePickup: false);
        var after = before with { GlobalScaleFloor = 1000 };

        var summary = QuotationChangeSummary.HeaderChanged(before, after, Colombian);

        Assert.NotNull(summary);
        Assert.Contains("descuento global (escala desde 1.000 unidades)", summary);
    }

    [Fact]
    public void ClearingTheGlobalScaleFloorIsReported()
    {
        var before = Snapshot(null, isStorePickup: false) with { GlobalScaleFloor = 1000 };
        var after = before with { GlobalScaleFloor = null };

        var summary = QuotationChangeSummary.HeaderChanged(before, after, Colombian);

        Assert.NotNull(summary);
        Assert.Contains("quitó el descuento global", summary);
    }

    // El detal viaja con el encabezado desde el 2026-09-23, igual que el piso. Sin contarlo, un
    // guardado que sólo prende el detal no deja rastro, y es el que más cambia el total.
    [Fact]
    public void TurningRetailOnIsReported()
    {
        var before = Snapshot(null, isStorePickup: false);
        var after = before with { IsRetail = true };

        var summary = QuotationChangeSummary.HeaderChanged(before, after, Colombian);

        Assert.Equal("Editó detal (ninguna línea recibe descuento).", summary);
    }

    [Fact]
    public void TurningRetailOffIsReported()
    {
        var before = Snapshot(null, isStorePickup: false) with { IsRetail = true };
        var after = before with { IsRetail = false };

        var summary = QuotationChangeSummary.HeaderChanged(before, after, Colombian);

        Assert.Equal("Editó quitó el detal.", summary);
    }

    // Prender el detal se lleva el piso: las dos cosas pasaron y las dos se cuentan, detal
    // primero porque es la causa.
    [Fact]
    public void TurningRetailOnOverAFloorReportsBoth()
    {
        var before = Snapshot(null, isStorePickup: false) with { GlobalScaleFloor = 20 };
        var after = before with { IsRetail = true, GlobalScaleFloor = null };

        var summary = QuotationChangeSummary.HeaderChanged(before, after, Colombian);

        Assert.Equal(
            "Editó detal (ninguna línea recibe descuento), quitó el descuento global.", summary);
    }

    // El pedido no tiene resumen de encabezado: deja una fila propia con este texto, igual que
    // GlobalScaleFloorChanged.
    [Fact]
    public void RetailChangedNamesTheEffect()
    {
        Assert.Equal(
            "Marcó la cotización como detal: ninguna línea recibe descuento.",
            QuotationChangeSummary.RetailChanged(true));
        Assert.Equal(
            "Quitó el detal: las líneas vuelven a su descuento por escala.",
            QuotationChangeSummary.RetailChanged(false));
    }

    // Spec 2026-10-17 §5.4: el historial registra el cambio de transportadora, de modo, de valor y de
    // contraentrega. El valor se dice porque es la noticia, como la cantidad de una línea.
    [Fact]
    public void ReportsCarrierModeAmountAndCashOnDeliveryChanges()
    {
        var carrierId = Guid.CreateVersion7();
        var without = Snapshot(null, isStorePickup: false);
        var with = without with
        {
            CarrierId = carrierId,
            CarrierName = "Coordinadora",
            FreightChargeMode = FreightChargeMode.Charged,
            FreightAmount = 15000m,
            PaymentMode = PaymentMode.CashOnDelivery,
        };

        Assert.Equal(
            "Editó transportadora (Coordinadora), cobro del envío (cobrado), valor del envío (15.000), contraentrega.",
            QuotationChangeSummary.HeaderChanged(without, with, Colombian));
        Assert.Equal(
            "Editó quitó la transportadora, quitó el cobro del envío, quitó la contraentrega.",
            QuotationChangeSummary.HeaderChanged(with, without, Colombian));
        Assert.Equal(
            "Editó valor del envío (18.000).",
            QuotationChangeSummary.HeaderChanged(with, with with { FreightAmount = 18000m }, Colombian));
    }

    // Pasar a recoger en tienda limpia el envío: la fila lo dice una vez, no campo por campo.
    [Fact]
    public void SwitchingToPickupDoesNotListTheClearedShipping()
    {
        var before = Snapshot(null, isStorePickup: false) with
        {
            CarrierId = Guid.CreateVersion7(),
            CarrierName = "Coordinadora",
            FreightChargeMode = FreightChargeMode.Free,
        };

        var summary = QuotationChangeSummary.HeaderChanged(before, Snapshot(null, isStorePickup: true), Colombian);

        Assert.Equal("Editó envío (recoger en tienda).", summary);
    }

    // Spec 2026-10-23 D-R6: la vigencia sale con el formato de fecha del tenant, no en ISO.
    [Fact]
    public void TheValidityIsPrintedWithTheTenantDateFormat()
    {
        var before = Snapshot(null, isStorePickup: false);
        var after = before with { ValidUntil = new DateOnly(2026, 12, 31) };
        var monthFirst = HistoryFormat.For(
            new("America/Bogota", "MM/dd/yyyy", "COP", Modules.Tenancy.Domain.TenantNumberFormats.CommaDecimal));

        Assert.Equal(
            "Editó vigencia (12/31/2026).",
            QuotationChangeSummary.HeaderChanged(before, after, monthFirst));
    }

    [Fact]
    public void QuantitiesUseTheTenantSeparators()
    {
        var dot = HistoryFormat.For(
            new("America/Bogota", "dd/MM/yyyy", "COP", Modules.Tenancy.Domain.TenantNumberFormats.DotDecimal));

        Assert.Equal("Agregó Tornillo x1,500.", QuotationChangeSummary.ItemAdded("Tornillo", 1500m, dot));
        Assert.Equal(
            "Cambió la cantidad de Tornillo: 1,5 → 2.",
            QuotationChangeSummary.ItemQuantityChanged("Tornillo", 1.5m, 2m, Colombian));
    }

    // Spec §7.8: cambiar qué retenciones elige la facturación propia es un cambio de encabezado aunque el texto de las
    // partes sea el mismo; el orden también cuenta, porque es el orden de las filas del documento.
    [Fact]
    public void ChangingASelectorIsAHeaderChange()
    {
        var retefuente = Guid.CreateVersion7();
        var reteIca = Guid.CreateVersion7();

        var added = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, false, billing: "Sede|||Calle 1||", billingWithholdingTaxRateIds: [retefuente]),
            Snapshot(null, false, billing: "Sede|||Calle 1||", billingWithholdingTaxRateIds: [retefuente, reteIca]),
            Colombian);
        var reordered = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, false, billing: "Sede|||Calle 1||", billingWithholdingTaxRateIds: [retefuente, reteIca]),
            Snapshot(null, false, billing: "Sede|||Calle 1||", billingWithholdingTaxRateIds: [reteIca, retefuente]),
            Colombian);
        var same = QuotationChangeSummary.HeaderChanged(
            Snapshot(null, false, billing: "Sede|||Calle 1||", billingWithholdingTaxRateIds: [retefuente]),
            Snapshot(null, false, billing: "Sede|||Calle 1||", billingWithholdingTaxRateIds: [retefuente]),
            Colombian);

        Assert.Contains("retenciones", added, StringComparison.Ordinal);
        Assert.Contains("retenciones", reordered, StringComparison.Ordinal);
        Assert.Null(same);
    }

    // Spec ReteICA por empresa §7.8: los textos exactos del porcentaje editado, con el separador del tenant y hasta tres
    // decimales sin ceros de sobra (plan P10).
    [Fact]
    public void WithholdingRateTextsFollowTheSpec()
    {
        Assert.Equal(
            "Cambió la tarifa de ReteICA Bogotá de 0,966 % a 0,8 %.",
            QuotationChangeSummary.WithholdingRateEdited("ReteICA Bogotá", 0.966m, 0.8m, Colombian));
        Assert.Equal(
            "Restableció la tarifa de ReteICA Bogotá a 0,966 %.",
            QuotationChangeSummary.WithholdingRateRestored("ReteICA Bogotá", 0.966m, Colombian));
        Assert.Equal(
            "Se volvió a calcular la ReteICA por cambio de municipio o de empresa; se descartó la tarifa editada (0,8 %).",
            QuotationChangeSummary.WithholdingOverrideDiscarded("ReteICA", 0.8m, Colombian));
        Assert.Equal(
            "Cambió el municipio de la operación de Bogotá, D.C. a Medellín.",
            QuotationChangeSummary.OperationCityChanged("Bogotá, D.C.", "Medellín"));
        Assert.Equal(
            "Aplicó ReteICA Bogotá, D.C. por facturación propia",
            QuotationChangeSummary.ManualMunicipalWithholdingApplied("ReteICA", "Bogotá, D.C."));
    }

    [Fact]
    public void PercentagesUseTheTenantSeparator()
    {
        var dot = HistoryFormat.For(
            new("America/Bogota", "dd/MM/yyyy", "COP", Modules.Tenancy.Domain.TenantNumberFormats.DotDecimal));

        Assert.Equal("0.966 %", dot.Percentage(0.966m));
        Assert.Equal("4 %", Colombian.Percentage(4m));
        Assert.Equal("2,5 %", Colombian.Percentage(2.5m));
    }
}
