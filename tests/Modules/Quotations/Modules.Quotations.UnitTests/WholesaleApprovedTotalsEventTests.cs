using System.Text.Json;
using BuildingBlocks.Domain.Taxes;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El evento de aprobación del mayorista lleva la foto de los totales (spec 2026-12-17, rama 1 R1): envío,
/// excedente de IVA, retenciones con desglose y neto, ya calculados en el <see cref="Order"/> aprobado. Los
/// campos nuevos se agregan al final; los viejos quedan intactos y los fija <see cref="OrderEventContractTests"/>.
/// </summary>
public sealed class WholesaleApprovedTotalsEventTests
{
    private static readonly DateTimeOffset Now = WholesaleOrderFixtures.Now;

    private readonly QuotationsDbContext _context = new QuotationsDbContextFactory().CreateDbContext([]);

    /// <summary>Retefuente del 2,5 % sin base mínima, como en los tests de <c>DocumentTotals</c>.</summary>
    private static readonly WithholdingRate Retefuente =
        new(Guid.CreateVersion7(), "Retefuente", TaxCountries.RetefuenteType, "CO", 2.5m, null, null, null);

    private JsonElement PublishApproved(Order order)
    {
        new QuotationLifecycleEventPublisher(_context).PublishWholesaleApproved(order, Now);
        var message = Assert.Single(
            _context.Outbox.Local, candidate => candidate.EventName == "quotations.order.wholesale-approved.v1");
        return JsonDocument.Parse(message.PayloadJson).RootElement.Clone();
    }

    /// <summary>El caso base del spec (R8): una línea de 7 × $10.000 al 19 % (IVA incl.), envío cobrado de
    /// $10.000 al 19 % y Retefuente del 2,5 %.</summary>
    private static Order ApprovedOrder(bool customerVatSurplus)
    {
        var order = Order.CreateFromWholesale(
            OrderId.New(),
            WholesaleOrderFixtures.TenantId,
            "PED-2026-0043",
            new OrderHeader(
                WholesaleOrderFixtures.ClientId,
                WholesaleOrderFixtures.Advisor,
                "COP",
                null,
                IsRetail: false,
                null,
                CustomerVatSurplus: customerVatSurplus,
                []),
            QuotationParties.Empty,
            WholesaleOrderFixtures.Account,
            [WholesaleOrderFixtures.Line(Guid.CreateVersion7(), 7m, 10_000m, taxPercentage: 19)],
            null,
            WholesaleOrderFixtures.Advisor,
            Now,
            DateOnly.FromDateTime(Now.UtcDateTime),
            WholesaleOrderFixtures.BuyerTenantId,
            WholesaleOrderFixtures.PurchaseOrderId,
            WholesaleOrderFixtures.PurchaseOrderNumber);
        order.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Charged, 10_000m, 19), WholesaleOrderFixtures.Advisor, Now);
        order.SetWithholdings([Retefuente], WholesaleOrderFixtures.Advisor, Now);
        order.ApproveWholesale(WholesaleOrderFixtures.Advisor, Now);
        return order;
    }

    [Fact]
    public void TheApprovalCarriesTheFreightAndTheWithholdingPhoto()
    {
        var order = ApprovedOrder(customerVatSurplus: false);

        var payload = PublishApproved(order);

        // La foto que viaja, contra los miembros del pedido aprobado.
        Assert.Equal(order.FreightSubtotal, payload.GetProperty("freightSubtotal").GetDecimal());
        Assert.Equal(order.FreightTaxAmount, payload.GetProperty("freightTaxAmount").GetDecimal());
        Assert.Equal(order.AppliesVatSurplus, payload.GetProperty("vatSurplus").GetBoolean());
        Assert.Equal(order.TaxAmount, payload.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(order.Total, payload.GetProperty("total").GetDecimal());
        Assert.Equal(order.RetentionAmount, payload.GetProperty("retentionAmount").GetDecimal());
        Assert.Equal(order.NetTotal, payload.GetProperty("netTotal").GetDecimal());
        // Y los números del ejemplo del spec: 58.823,53 + 11.176,47 + 8.403,36 + 1.596,64 = 80.000,00.
        Assert.Equal(8403.36m, payload.GetProperty("freightSubtotal").GetDecimal());
        Assert.Equal(1596.64m, payload.GetProperty("freightTaxAmount").GetDecimal());
        Assert.False(payload.GetProperty("vatSurplus").GetBoolean());
        Assert.Equal(11176.47m, payload.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(80000.00m, payload.GetProperty("total").GetDecimal());
        Assert.Equal(1470.59m, payload.GetProperty("retentionAmount").GetDecimal());
        Assert.Equal(78529.41m, payload.GetProperty("netTotal").GetDecimal());
        var withholding = Assert.Single(payload.GetProperty("withholdings").EnumerateArray());
        Assert.Equal("Retefuente", withholding.GetProperty("name").GetString());
        Assert.Equal(2.5m, withholding.GetProperty("ratePercent").GetDecimal());
        Assert.Equal(58823.53m, withholding.GetProperty("base").GetDecimal());
        Assert.Equal(1470.59m, withholding.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public void WithVatSurplusTheHeaderTaxAndTheFreightTaxTravelAsZero()
    {
        var order = ApprovedOrder(customerVatSurplus: true);

        var payload = PublishApproved(order);

        Assert.True(payload.GetProperty("vatSurplus").GetBoolean());
        Assert.Equal(0m, payload.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(0m, payload.GetProperty("freightTaxAmount").GetDecimal());
        // El total queda sin el IVA del encabezado ni del envío: 58.823,53 + 8.403,36.
        Assert.Equal(67226.89m, payload.GetProperty("total").GetDecimal());
        // La retención no la mueve el excedente: sale del subtotal sin IVA de las líneas (R4).
        Assert.Equal(1470.59m, payload.GetProperty("retentionAmount").GetDecimal());
        Assert.Equal(65756.30m, payload.GetProperty("netTotal").GetDecimal());
        // La línea conserva su IVA: el excedente es del encabezado, no de las líneas.
        Assert.Equal(11176.47m, order.Items.Single().Amounts.TaxAmount);
    }

    [Fact]
    public void AnApprovedOrderWithoutFreightOrWithholdingsTravelsWithZerosAndAnEmptyList()
    {
        var order = WholesaleOrderFixtures.Wholesale(WholesaleOrderFixtures.Line(Guid.CreateVersion7(), 4m, 10_000m));
        order.ApproveWholesale(WholesaleOrderFixtures.Advisor, Now);

        var payload = PublishApproved(order);

        Assert.Equal(0m, payload.GetProperty("freightSubtotal").GetDecimal());
        Assert.Equal(0m, payload.GetProperty("freightTaxAmount").GetDecimal());
        Assert.False(payload.GetProperty("vatSurplus").GetBoolean());
        Assert.Equal(0m, payload.GetProperty("retentionAmount").GetDecimal());
        Assert.Equal(order.NetTotal, payload.GetProperty("netTotal").GetDecimal());
        Assert.Empty(payload.GetProperty("withholdings").EnumerateArray());
    }
}