using BuildingBlocks.Domain.Pricing;
using BuildingBlocks.Domain.Taxes;
using Modules.Purchases.Domain;
using DocumentTotals = Modules.Quotations.Domain.DocumentTotals;
using FreightAmounts = Modules.Quotations.Domain.FreightAmounts;
using FreightChargeMode = Modules.Quotations.Domain.FreightChargeMode;
using LineAmountsView = Modules.Quotations.Domain.LineAmountsView;
using WithholdingRate = Modules.Quotations.Domain.WithholdingRate;
using static Modules.Purchases.UnitTests.PurchaseOrderTestData;

namespace Modules.Purchases.UnitTests;

public sealed class PurchaseOrderTotalsTests
{
    [Fact]
    public void TotalsAddTaxOnTopOfTheCostWithoutTax()
    {
        var order = Order(lines: [Line(quantity: 3m, unitCost: 10.00m, taxRatePercent: 19m), Line(quantity: 1m, unitCost: 5.55m, taxRatePercent: 0m)]);

        Assert.Equal(new PurchaseOrderTotals(35.55m, 5.70m, 41.25m), order.Totals());
        Assert.Equal(30.00m, order.Lines[0].Subtotal);
        Assert.Equal(5.70m, order.Lines[0].Tax);
    }

    [Fact]
    public void AnOrderWithAPricelessLineHasNoTotalsAndOneWithAllPricesStillDoes()
    {
        var order = LinkedOrder([LinkedLine(code: "A"), LinkedLine(code: "B")], withPrices: false);
        Assert.Null(order.Totals());
        Assert.Null(order.RequestedTotals());

        order.Replace(SupplierId, SupplierTenantId, "COP", null, [LinkedLine(quantity: 3m, unitCost: 100m, taxRatePercent: 0m, unitPrice: 100m)], Now);

        Assert.Equal(new PurchaseOrderTotals(300m, 0m, 300m), order.Totals());
        Assert.Equal(new PurchaseOrderTotals(300m, 0m, 300m), order.RequestedTotals());
    }

    [Fact]
    public void LineTaxIsRoundedAwayFromZeroPerLine()
    {
        Assert.Equal(0.03m, PurchaseOrderMath.Tax(0.25m, 10m));
        Assert.Equal(0.13m, PurchaseOrderMath.Subtotal(0.5m, 0.25m));
    }

    [Fact]
    public void SumOfAnEmptyListIsZero() =>
        Assert.Equal(new PurchaseOrderTotals(0m, 0m, 0m), PurchaseOrderMath.Sum([]));

    [Fact]
    public void TotalsUseConfirmedValuesOnceConfirmedAndRequestedStaysOriginal()
    {
        var order = Order(lines: [Line(quantity: 2m, unitCost: 10m, taxRatePercent: 0m)]);
        Assert.Equal(20m, order.Totals()!.Subtotal);
        order.Send(MemberId, Now);

        order.Confirm([new PurchaseOrderLineConfirmation(order.Lines[0].Id, 1m, 12m)], MemberId, Now);

        Assert.Equal(12m, order.Totals()!.Subtotal);
        Assert.Equal(12m, order.Lines[0].Subtotal);
        Assert.Equal(20m, order.Lines[0].RequestedSubtotal);
        Assert.Equal(20m, order.RequestedTotals()!.Subtotal);
    }

    [Fact]
    public void ARejectedLineAddsNothingToTheConfirmedTotals()
    {
        var order = Order(lines: [Line(quantity: 2m, unitCost: 10m, taxRatePercent: 19m), Line(quantity: 1m, unitCost: 100m, taxRatePercent: 19m)]);
        order.Send(MemberId, Now);

        order.Confirm(
            [
                new PurchaseOrderLineConfirmation(order.Lines[0].Id, 2m, 10m),
                new PurchaseOrderLineConfirmation(order.Lines[1].Id, 0m, 100m),
            ],
            MemberId,
            Now);

        Assert.Equal(new PurchaseOrderTotals(20m, 3.80m, 23.80m), order.Totals());
        Assert.Equal(new PurchaseOrderTotals(120m, 22.80m, 142.80m), order.RequestedTotals());
    }

    [Fact]
    public void ACancelledAfterConfirmOrderKeepsTheConfirmedTotals()
    {
        var order = Order(lines: [Line(quantity: 2m, unitCost: 10m, taxRatePercent: 19m)]);
        order.Send(MemberId, Now);
        order.Confirm([new PurchaseOrderLineConfirmation(order.Lines[0].Id, 1m, 10m)], MemberId, Now);
        var confirmed = order.Totals();

        order.Cancel(MemberId, Now);

        Assert.Equal(new PurchaseOrderTotals(10m, 1.90m, 11.90m), confirmed);
        Assert.Equal(confirmed, order.Totals());
    }

    // Spec 2026-12-17 R1/R2: la línea vinculada calcula con la cuenta del pedido del mayorista (total sobre el precio con IVA,
    // IVA extraído, subtotal = total − IVA), no con el neto redondeado más el IVA encima (que daba 69.999,99).
    [Fact]
    public void ALinkedLineTotalsLikeTheWholesalerOrder()
    {
        var order = LinkedOrder([LinkedLine(quantity: 7m, unitCost: 8403.36m, taxRatePercent: 19m, unitPrice: 10000m)]);

        Assert.Equal(new PurchaseOrderTotals(58823.53m, 11176.47m, 70000.00m), order.Totals());
        Assert.Equal(new PurchaseOrderTotals(58823.53m, 11176.47m, 70000.00m), order.RequestedTotals());
        Assert.Equal((58823.53m, 11176.47m), (order.Lines[0].Subtotal!.Value, order.Lines[0].Tax!.Value));
    }

    // R5: precios con y sin centavos y varias líneas, para que los redondeos se acumulen; subtotal + IVA = total.
    [Fact]
    public void SeveralLinkedLinesWithCentsAddUpToTheWholesalerTotals()
    {
        var order = LinkedOrder(
            [
                LinkedLine(quantity: 7m, unitCost: 8403.36m, unitPrice: 10000m, code: "A"),
                LinkedLine(quantity: 3m, unitCost: 8403.35m, unitPrice: 9999.99m, code: "B"),
                LinkedLine(quantity: 11m, unitCost: 1037.45m, unitPrice: 1234.57m, code: "C"),
            ]);

        var totals = order.Totals()!;

        Assert.Equal(new PurchaseOrderTotals(95445.58m, 18134.66m, 113580.24m), totals);
        Assert.Equal(totals.Total, totals.Subtotal + totals.Tax);
        Assert.Equal([58823.53m, 25210.06m, 11411.99m], order.Lines.Select(line => line.Subtotal!.Value));
        Assert.Equal([11176.47m, 4789.91m, 2168.28m], order.Lines.Select(line => line.Tax!.Value));
    }

    // R1: la cuenta con IVA extraído, sola. Con tasa 0 no hay IVA y el subtotal es el total.
    [Theory]
    [InlineData(7, 10000, 19, 58823.53, 11176.47)]
    [InlineData(3, 9999.99, 19, 25210.06, 4789.91)]
    [InlineData(5, 2380.5, 5, 11335.71, 566.79)]
    [InlineData(2, 8500, 0, 17000, 0)]
    public void TheVatIncludedLineExtractsTheTaxFromTheRoundedTotal(
        decimal quantity, decimal grossUnitPrice, decimal taxRate, decimal subtotal, decimal tax)
    {
        var order = LinkedOrder([LinkedLine(quantity: quantity, unitCost: PurchaseOrderMath.NetOfVat(grossUnitPrice, taxRate), taxRatePercent: taxRate, unitPrice: grossUnitPrice)]);

        Assert.Equal(new PurchaseOrderTotals(subtotal, tax, subtotal + tax), order.Totals());
    }

    // No objetivo del spec: la orden externa sigue con el costo pactado sin IVA y el IVA encima (D-19).
    [Fact]
    public void AnExternalOrderKeepsAddingTaxOnTopOfTheAgreedCost()
    {
        var order = Order(lines: [Line(quantity: 7m, unitCost: 8403.36m, taxRatePercent: 19m)]);

        Assert.Equal(new PurchaseOrderTotals(58823.52m, 11176.47m, 69999.99m), order.Totals());
    }

    [Fact]
    public void RequestedTotalsIgnoreAddedLines()
    {
        var order = SentLinkedOrder([LinkedLine(quantity: 2m, unitCost: 100m, taxRatePercent: 0m, unitPrice: 100m)]);
        var sent = order.Lines[0];

        order.ApplyWholesalerApproval(
            [FinalOf(sent), new WholesalerFinalLine(null, Guid.CreateVersion7(), "NEW", "Nueva", 3m, 50m, 0m)],
            Now);

        Assert.Equal(0m, order.Lines[1].RequestedSubtotal);
        Assert.Equal(new PurchaseOrderTotals(200m, 0m, 200m), order.RequestedTotals());
        Assert.Equal(new PurchaseOrderTotals(350m, 0m, 350m), order.Totals());
    }

    /// <summary>Retefuente del 2,5 % sin base mínima, como en los tests de <c>DocumentTotals</c>.</summary>
    private static WithholdingRate Retefuente() =>
        new(Guid.CreateVersion7(), "Retefuente", TaxCountries.RetefuenteType, "CO", 2.5m, null, null, null);

    // Spec 2026-12-17 rama 1 (R3/R8): el caso base del owner — 7 × $10.000 al 19 %, envío $10.000 cobrado al 19 %,
    // Retefuente 2,5 % — los totales de la orden igualan a DocumentTotals, el cálculo real del pedido del mayorista.
    [Fact]
    public void AnApprovedLinkedOrderTotalsLikeTheWholesalerOrder()
    {
        var order = SentLinkedOrder([LinkedLine(quantity: 7m, unitCost: 8403.36m, taxRatePercent: 19m, unitPrice: 10000m)]);
        var line = order.Lines[0];
        var rounding = PriceRounding.LegacyFor("COP");

        order.ApplyWholesalerApproval(
            [FinalOf(line, 7m, 8403.36m)],
            Now,
            new WholesalerApprovalHeader(
                8403.36m, 1596.64m, false, 1470.59m,
                [new WholesalerWithholding("Retefuente", 2.5m, 58823.53m, 1470.59m)]));

        var totals = order.Totals()!;
        var wholesalerLine = VatIncludedLine.Compute(7m, 10_000m, 0m, 19, rounding);
        var expected = DocumentTotals.Compute(
            [new LineAmountsView(wholesalerLine.Subtotal, wholesalerLine.DiscountAmountWithoutTax, wholesalerLine.TaxAmount)],
            FreightAmounts.For(FreightChargeMode.Charged, 10_000m, 19, "COP", "CO", rounding),
            appliesVatSurplus: false,
            [Retefuente()]);

        // Mismos insumos por los dos caminos: la línea, el envío y la tasa del pedido del mayorista contra la orden.
        Assert.Equal((expected.Subtotal, expected.TaxAmount, expected.Total), (totals.Subtotal, totals.Tax, totals.Total));
        Assert.Equal((expected.FreightSubtotal, expected.FreightTaxAmount), (totals.FreightSubtotal, totals.FreightTax));
        Assert.Equal((expected.RetentionAmount, expected.NetTotal), (totals.RetentionAmount, totals.NetTotal));
        var withholding = Assert.Single(totals.Withholdings);
        var expectedWithholding = Assert.Single(expected.Withholdings);
        Assert.Equal(
            (expectedWithholding.Rate.Name, expectedWithholding.Rate.Percentage, expectedWithholding.Base, expectedWithholding.Amount),
            (withholding.Name, withholding.TaxRatePercent, withholding.Base, withholding.Amount));
    }

    // R4/R8: con excedente de IVA el encabezado pone el IVA en 0 (el del envío también, como viaja en el evento),
    // la línea conserva el suyo y el neto sigue restando la retención.
    [Fact]
    public void AVatSurplusOrderZeroesTheHeaderTaxButKeepsTheLineTax()
    {
        var order = SentLinkedOrder([LinkedLine(quantity: 7m, unitCost: 8403.36m, taxRatePercent: 19m, unitPrice: 10000m)]);
        var line = order.Lines[0];
        var rounding = PriceRounding.LegacyFor("COP");

        order.ApplyWholesalerApproval(
            [FinalOf(line, 7m, 8403.36m)],
            Now,
            new WholesalerApprovalHeader(
                8403.36m, 0m, true, 1470.59m,
                [new WholesalerWithholding("Retefuente", 2.5m, 58823.53m, 1470.59m)]));

        var totals = order.Totals()!;
        var wholesalerLine = VatIncludedLine.Compute(7m, 10_000m, 0m, 19, rounding);
        var expected = DocumentTotals.Compute(
            [new LineAmountsView(wholesalerLine.Subtotal, wholesalerLine.DiscountAmountWithoutTax, wholesalerLine.TaxAmount)],
            FreightAmounts.For(FreightChargeMode.Charged, 10_000m, 19, "COP", "CO", rounding),
            appliesVatSurplus: true,
            [Retefuente()]);

        Assert.Equal((expected.TaxAmount, expected.FreightTaxAmount, expected.Total, expected.NetTotal),
            (totals.Tax, totals.FreightTax, totals.Total, totals.NetTotal));
        // Los números del ejemplo del spec con excedente: 58.823,53 + 8.403,36 = 67.226,89 facturado, 65.756,30 neto.
        Assert.Equal(67226.89m, totals.Total);
        Assert.Equal(65756.30m, totals.NetTotal);
        // R4: el excedente es del encabezado; la línea conserva su IVA.
        Assert.Equal(11176.47m, line.Tax);
    }

    // R6: una orden aprobada antes del cambio (o un evento sin la foto) se lee con envío y retenciones en 0:
    // el neto es el total y no hay desglose.
    [Fact]
    public void AnOrderApprovedWithoutThePhotoReadsFreightAndRetentionsAsZero()
    {
        var order = SentLinkedOrder([LinkedLine(quantity: 7m, unitCost: 8403.36m, taxRatePercent: 19m, unitPrice: 10000m)]);
        var line = order.Lines[0];

        order.ApplyWholesalerApproval([FinalOf(line, 7m, 8403.36m)], Now);

        var totals = order.Totals()!;
        Assert.Equal(new PurchaseOrderTotals(58823.53m, 11176.47m, 70000.00m), totals);
        Assert.Equal(0m, totals.FreightSubtotal);
        Assert.Equal(0m, totals.FreightTax);
        Assert.False(totals.VatSurplus);
        Assert.Equal(0m, totals.RetentionAmount);
        Assert.Equal(70000.00m, totals.NetTotal);
        Assert.Empty(totals.Withholdings);
    }
}
