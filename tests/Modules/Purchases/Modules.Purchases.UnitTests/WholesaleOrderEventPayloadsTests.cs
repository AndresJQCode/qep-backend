using Modules.Purchases.Infrastructure.Messaging;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Mayorista fase 3 (Task 7): los eventos de vuelta del mayorista se leen por nombre (camelCase), como los escribe
/// <c>QuotationLifecycleEventPublisher</c>. Un payload roto es determinista: se lee como inválido y el procesador lo marca sin
/// efecto.
/// </summary>
public sealed class WholesaleOrderEventPayloadsTests
{
    private static readonly Guid Wholesaler = Guid.Parse("0196f1a0-0000-7000-8000-000000000001");
    private static readonly Guid Order = Guid.Parse("0196f1a0-0000-7000-8000-000000000002");
    private static readonly Guid Buyer = Guid.Parse("0196f1a0-0000-7000-8000-000000000003");
    private static readonly Guid PurchaseOrder = Guid.Parse("0196f1a0-0000-7000-8000-000000000004");
    private static readonly Guid SourceLine = Guid.Parse("0196f1a0-0000-7000-8000-000000000005");
    private static readonly Guid VariantA = Guid.Parse("0196f1a0-0000-7000-8000-000000000006");
    private static readonly Guid VariantB = Guid.Parse("0196f1a0-0000-7000-8000-000000000007");

    [Fact]
    public void ReadsAnApprovalWithANullSourceLineId()
    {
        var json = $$"""
            {"tenantId":"{{Wholesaler}}","orderId":"{{Order}}","orderNumber":"PED-0042","buyerTenantId":"{{Buyer}}",
             "purchaseOrderId":"{{PurchaseOrder}}","currency":"COP","approvedAt":"2026-11-18T10:00:00+00:00",
             "lines":[
               {"sourcePurchaseOrderLineId":"{{SourceLine}}","variantId":"{{VariantA}}","code":"ACE-1","name":"Aceite",
                "quantity":3,"unitPrice":11900,"taxPercentage":19},
               {"sourcePurchaseOrderLineId":null,"variantId":"{{VariantB}}","code":"JAB-2","name":"Jabón",
                "quantity":1.5,"unitPrice":5000,"taxPercentage":0}]}
            """;

        Assert.True(WholesaleOrderEventPayloads.TryReadApproved(json, out var approval));

        Assert.Equal((Wholesaler, Order, Buyer, PurchaseOrder, "COP"), (approval.WholesalerTenantId, approval.OrderId, approval.BuyerTenantId, approval.PurchaseOrderId, approval.Currency));
        Assert.Equal(
            [
                new Application.WholesaleApprovedLine(SourceLine, VariantA, "ACE-1", "Aceite", 3m, 11900m, 19m),
                new Application.WholesaleApprovedLine(null, VariantB, "JAB-2", "Jabón", 1.5m, 5000m, 0m),
            ],
            approval.Lines);
    }

    [Fact]
    public void ReadsACancellation()
    {
        var json = $$"""
            {"tenantId":"{{Wholesaler}}","orderId":"{{Order}}","buyerTenantId":"{{Buyer}}","purchaseOrderId":"{{PurchaseOrder}}",
             "cancelledAt":"2026-11-18T10:00:00+00:00","byBuyer":false}
            """;

        Assert.True(WholesaleOrderEventPayloads.TryReadCancelled(json, out var cancellation));

        Assert.Equal(new Application.WholesaleCancellation(Wholesaler, Order, Buyer, PurchaseOrder), cancellation);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"tenantId":"x","orderId":"y"}""")]
    [InlineData("""{"tenantId":"0196f1a0-0000-7000-8000-000000000001","orderId":"0196f1a0-0000-7000-8000-000000000002","buyerTenantId":"0196f1a0-0000-7000-8000-000000000003","purchaseOrderId":"0196f1a0-0000-7000-8000-000000000004","currency":"COP","lines":"nope"}""")]
    [InlineData("""{"tenantId":"0196f1a0-0000-7000-8000-000000000001","orderId":"0196f1a0-0000-7000-8000-000000000002","buyerTenantId":"0196f1a0-0000-7000-8000-000000000003","purchaseOrderId":"0196f1a0-0000-7000-8000-000000000004","currency":"","lines":[]}""")]
    public void AMalformedPayloadIsNotReadable(string json) =>
        Assert.False(WholesaleOrderEventPayloads.TryReadApproved(json, out _));

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"tenantId":1,"orderId":"0196f1a0-0000-7000-8000-000000000002"}""")]
    public void AMalformedCancellationIsNotReadable(string json) =>
        Assert.False(WholesaleOrderEventPayloads.TryReadCancelled(json, out _));

    // Spec 2026-12-17 rama 1 (R1): el evento de aprobación trae la foto de los totales del pedido del mayorista —
    // envío, excedente de IVA y retenciones con desglose— y Compras la guarda sin recalcar (R2).
    [Fact]
    public void ReadsTheTotalsPhotoOfAnApproval()
    {
        var json = $$"""
            {"tenantId":"{{Wholesaler}}","orderId":"{{Order}}","buyerTenantId":"{{Buyer}}","purchaseOrderId":"{{PurchaseOrder}}",
             "currency":"COP","freightSubtotal":8403.36,"freightTaxAmount":1596.64,"vatSurplus":false,
             "taxAmount":11176.47,"total":80000.00,"retentionAmount":1470.59,"netTotal":78529.41,
             "withholdings":[{"name":"Retefuente","ratePercent":2.5,"base":58823.53,"amount":1470.59}],
             "lines":[{"sourcePurchaseOrderLineId":"{{SourceLine}}","variantId":"{{VariantA}}","code":"ACE-1","name":"Aceite",
              "quantity":7,"unitPrice":10000,"taxPercentage":19}]}
            """;

        Assert.True(WholesaleOrderEventPayloads.TryReadApproved(json, out var approval));

        Assert.NotNull(approval!.Totals);
        var totals = approval.Totals;
        Assert.Equal((8403.36m, 1596.64m, false, 1470.59m), (totals.FreightSubtotal, totals.FreightTaxAmount, totals.VatSurplus, totals.RetentionAmount));
        var withholding = Assert.Single(totals.Withholdings);
        Assert.Equal(("Retefuente", 2.5m, 58823.53m, 1470.59m), (withholding.Name, withholding.TaxRatePercent, withholding.Base, withholding.Amount));
    }

    // R1/R6: un evento publicado antes del cambio no trae los campos nuevos: se lee igual y la foto queda en cero,
    // que es como quedan las órdenes aprobadas antes del cambio.
    [Fact]
    public void AnApprovalWithoutTheTotalsFieldsIsReadWithAnEmptyPhoto()
    {
        var json = $$"""
            {"tenantId":"{{Wholesaler}}","orderId":"{{Order}}","buyerTenantId":"{{Buyer}}","purchaseOrderId":"{{PurchaseOrder}}",
             "currency":"COP",
             "lines":[{"sourcePurchaseOrderLineId":"{{SourceLine}}","variantId":"{{VariantA}}","code":"ACE-1","name":"Aceite",
              "quantity":3,"unitPrice":11900,"taxPercentage":19}]}
            """;

        Assert.True(WholesaleOrderEventPayloads.TryReadApproved(json, out var approval));

        Assert.NotNull(approval!.Totals);
        var totals = approval.Totals;
        Assert.Equal((0m, 0m, false, 0m), (totals.FreightSubtotal, totals.FreightTaxAmount, totals.VatSurplus, totals.RetentionAmount));
        Assert.Empty(totals.Withholdings);
    }

    // Tarjeta 941: el motivo de las líneas finales y el de las quitadas.
    [Fact]
    public void ReadsTheReasonsOfFinalAndRemovedLines()
    {
        var json = $$"""
            {"tenantId":"{{Wholesaler}}","orderId":"{{Order}}","buyerTenantId":"{{Buyer}}","purchaseOrderId":"{{PurchaseOrder}}",
             "currency":"COP",
             "lines":[{"sourcePurchaseOrderLineId":"{{SourceLine}}","variantId":"{{VariantA}}","code":"ACE-1","name":"Aceite",
              "quantity":3,"unitPrice":11900,"taxPercentage":19,"changeReason":"Venía en caja de 3"}],
             "removedLines":[{"sourcePurchaseOrderLineId":"{{VariantB}}","changeReason":"Descontinuado"},
              {"sourcePurchaseOrderLineId":"{{Order}}","changeReason":null}]}
            """;

        Assert.True(WholesaleOrderEventPayloads.TryReadApproved(json, out var approval));

        Assert.Equal("Venía en caja de 3", Assert.Single(approval.Lines).ChangeReason);
        Assert.Equal(
            new KeyValuePair<Guid, string>(VariantB, "Descontinuado"), Assert.Single(approval.RemovedReasons!));
    }

    [Fact]
    public void AnApprovalWithoutReasonsIsReadWithoutThem()
    {
        var json = $$"""
            {"tenantId":"{{Wholesaler}}","orderId":"{{Order}}","orderNumber":"PED-0042","buyerTenantId":"{{Buyer}}",
             "purchaseOrderId":"{{PurchaseOrder}}","currency":"COP","approvedAt":"2026-11-18T10:00:00+00:00",
             "lines":[
               {"sourcePurchaseOrderLineId":"{{SourceLine}}","variantId":"{{VariantA}}","code":"ACE-1","name":"Aceite",
                "quantity":3,"unitPrice":11900,"taxPercentage":19},
               {"sourcePurchaseOrderLineId":null,"variantId":"{{VariantB}}","code":"JAB-2","name":"Jabón",
                "quantity":1.5,"unitPrice":5000,"taxPercentage":0}]}
            """;

        Assert.True(WholesaleOrderEventPayloads.TryReadApproved(json, out var approval));

        Assert.All(approval.Lines, line => Assert.Null(line.ChangeReason));
        Assert.Empty(approval.RemovedReasons!);
    }

    [Fact]
    public void AReasonOfAnotherTypeIsReadAsAbsent()
    {
        var json = $$"""
            {"tenantId":"{{Wholesaler}}","orderId":"{{Order}}","buyerTenantId":"{{Buyer}}","purchaseOrderId":"{{PurchaseOrder}}",
             "currency":"COP",
             "lines":[{"sourcePurchaseOrderLineId":"{{SourceLine}}","variantId":"{{VariantA}}","code":"ACE-1","name":"Aceite",
              "quantity":3,"unitPrice":11900,"taxPercentage":19,"changeReason":5}],
             "removedLines":"x"}
            """;

        Assert.True(WholesaleOrderEventPayloads.TryReadApproved(json, out var approval));

        Assert.Null(Assert.Single(approval.Lines).ChangeReason);
        Assert.Empty(approval.RemovedReasons!);
    }
}
