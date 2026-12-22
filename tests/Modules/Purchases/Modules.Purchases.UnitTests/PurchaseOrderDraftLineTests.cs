using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 617, CA-4 y CA-5: agregar una línea a un borrador sin rehacer el resto. Un producto nuevo va al final; uno que ya está suma
/// su cantidad y conserva su costo. Nunca reemplaza las líneas: las que estaban conservan sus ids.
/// </summary>
public sealed class PurchaseOrderDraftLineTests
{
    private static readonly DateTimeOffset Later = PurchaseOrderTestData.Now.AddHours(2);

    [Fact]
    public void ANewProductIsAddedAtTheEndAndKeepsTheOthers()
    {
        var charges = new ManualCharges(5000m, 950m, [new WholesalerWithholding("ReteFuente", 2.5m, 100000m, 2500m)]);
        var order = PurchaseOrder.Create(
            PurchaseOrderTestData.TenantId, "OC-0001", PurchaseOrderTestData.SupplierId, null, "COP", "Entregar en bodega",
            [PurchaseOrderTestData.Line(variantId: Guid.CreateVersion7()), PurchaseOrderTestData.Line(variantId: Guid.CreateVersion7())],
            PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now, charges: charges);
        var ids = order.Lines.Select(line => line.Id).ToList();
        var version = order.Version;
        var added = PurchaseOrderTestData.Line(quantity: 4m, unitCost: 7m, variantId: Guid.CreateVersion7());

        order.AddOrIncreaseLine(added, Later);

        Assert.Equal(3, order.Lines.Count);
        Assert.Equal(ids, order.Lines.Take(2).Select(line => line.Id));
        var last = order.Lines[2];
        Assert.Equal((added.VariantId, 4m, 7m), (last.VariantId, last.Quantity, last.UnitCost));
        Assert.Equal(version + 1, order.Version);
        Assert.Equal(Later, order.UpdatedAt);
        // No toca notas, envío, retenciones ni el estado.
        Assert.Equal("Entregar en bodega", order.Notes);
        Assert.Equal((5000m, 950m, 2500m), (order.FreightSubtotal, order.FreightTaxAmount, order.RetentionAmount));
        Assert.Single(order.Withholdings);
        Assert.Equal(PurchaseOrderStatus.Draft, order.Status);
    }

    [Fact]
    public void TheSameProductAddsItsQuantityAndKeepsItsCost()
    {
        var variantId = Guid.CreateVersion7();
        var order = PurchaseOrderTestData.Order([PurchaseOrderTestData.Line(quantity: 2m, unitCost: 10m, variantId: variantId)]);
        var lineId = order.Lines[0].Id;
        var version = order.Version;

        // El costo del vínculo cambió desde que se creó la línea: la línea conserva el suyo (puede haberlo escrito una persona).
        order.AddOrIncreaseLine(PurchaseOrderTestData.Line(quantity: 3m, unitCost: 99m, variantId: variantId), Later);

        var line = Assert.Single(order.Lines);
        Assert.Equal((lineId, 5m, 10m), (line.Id, line.Quantity, line.UnitCost));
        Assert.Equal(version + 1, order.Version);
    }

    [Fact]
    public void ALinkedOrderMatchesByTheWholesalerVariant()
    {
        var existing = PurchaseOrderTestData.LinkedLine(quantity: 2m);
        var order = PurchaseOrderTestData.LinkedOrder([existing]);
        var sameProduct = existing with { Quantity = 3m };
        var other = PurchaseOrderTestData.LinkedLine(quantity: 1m, code: "SKU-2");

        Assert.Same(order.Lines[0], order.LineOf(sameProduct));
        Assert.Null(order.LineOf(other));
        order.AddOrIncreaseLine(sameProduct, Later);
        order.AddOrIncreaseLine(other, Later);

        Assert.Equal([5m, 1m], order.Lines.Select(line => line.Quantity!.Value));
        Assert.Equal(existing.Listing!.SupplierVariantId, order.Lines[0].SupplierVariantId);
    }

    [Fact]
    public void ALineWithoutPriceIsAddedToALinkedDraft()
    {
        var order = PurchaseOrderTestData.LinkedOrder([PurchaseOrderTestData.LinkedLine()], withPrices: false);

        order.AddOrIncreaseLine(PurchaseOrderTestData.LinkedLine(code: "SKU-2"), Later, withPrices: false);

        Assert.Equal(2, order.Lines.Count);
        Assert.All(order.Lines, line => Assert.Null(line.UnitCost));
        Assert.All(order.Lines, line => Assert.Null(line.ListUnitPrice));
        Assert.False(order.HasPrices);
    }

    [Fact]
    public void ALineOfTheOtherModeOrOutsideDraftIsRejected()
    {
        var external = PurchaseOrderTestData.Order();
        var linked = PurchaseOrderTestData.LinkedOrder();
        var sent = PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Sent);

        Assert.Throws<ArgumentException>(() => external.AddOrIncreaseLine(PurchaseOrderTestData.LinkedLine(), Later));
        Assert.Throws<ArgumentException>(() => linked.AddOrIncreaseLine(PurchaseOrderTestData.Line(), Later));
        // Una orden externa nunca se guarda sin precio.
        Assert.Throws<ArgumentException>(() => external.AddOrIncreaseLine(PurchaseOrderTestData.Line(), Later, withPrices: false));
        var error = Assert.Throws<PurchasesDomainException>(() => sent.AddOrIncreaseLine(PurchaseOrderTestData.Line(), Later));

        Assert.Equal(PurchasesErrorCodes.NotDraft, error.Code);
        Assert.Single(external.Lines);
        Assert.Single(linked.Lines);
        Assert.Single(sent.Lines);
        Assert.Equal(1L, external.Version);
        Assert.Equal(1L, linked.Version);
    }
}
