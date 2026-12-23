using Modules.Purchases.Domain;
using static Modules.Purchases.UnitTests.PurchaseOrderTestData;

namespace Modules.Purchases.UnitTests;

/// <summary>Tarjeta 613: qué le falta vincular a una orden confirmada del mayorista, cómo se vincula y por qué no se recibe con líneas sin vincular.</summary>
public sealed class PurchaseOrderLinkingTests
{
    private static readonly IReadOnlySet<Guid> NoOwnVariants = new HashSet<Guid>();

    private static PurchaseOrder Confirmed(IReadOnlyList<PurchaseOrderLineDraft> lines, params WholesalerFinalLine[] extra)
    {
        var order = SentLinkedOrder(lines);
        var finals = order.Lines.Select(line => FinalOf(line)).Concat(extra).ToList();
        Assert.True(order.ApplyWholesalerApproval(finals, Now));
        return order;
    }

    private static void AssertCode(string code, Action act) =>
        Assert.Equal(code, Assert.Throws<PurchasesDomainException>(act).Code);

    [Fact]
    public void ALineWithoutOwnProductIsUnlinkedAndARejectedOneIsNot()
    {
        var order = SentLinkedOrder([LinkedLine(code: "A"), LinkedLine(code: "B"), LinkedLine(code: "C")]);
        var kept = order.Lines[0];
        var withProduct = order.Lines[1];
        order.ApplyWholesalerApproval([FinalOf(kept), FinalOf(withProduct)], Now);
        var ownVariant = Guid.CreateVersion7();
        order.LinkLineToCatalog(withProduct.Id, ownVariant, created: false);

        var unlinked = order.UnlinkedLines(new HashSet<Guid> { ownVariant });

        Assert.Equal(PurchaseOrderLineStatus.Rejected, order.Lines[2].Status);
        Assert.Equal([kept.Id], unlinked.Select(line => line.Id));
    }

    [Fact]
    public void ALineWhoseOwnVariantNoLongerExistsIsUnlinked()
    {
        var order = Confirmed([LinkedLine()]);
        var deleted = Guid.CreateVersion7();
        order.LinkLineToCatalog(order.Lines[0].Id, deleted, created: false);

        Assert.Equal([order.Lines[0].Id], order.UnlinkedLines(NoOwnVariants).Select(line => line.Id));
        Assert.Empty(order.UnlinkedLines(new HashSet<Guid> { deleted }));
    }

    [Fact]
    public void AnExternalOrderHasNoUnlinkedLines()
    {
        Assert.Empty(OrderIn(PurchaseOrderStatus.Confirmed).UnlinkedLines(NoOwnVariants));
        Assert.Empty(SentLinkedOrder().UnlinkedLines(NoOwnVariants));
    }

    [Fact]
    public void LinkingALineResolvesItsSiblingsAndBumpsTheVersionOnce()
    {
        var order = SentLinkedOrder([LinkedLine(code: "A"), LinkedLine(code: "B")]);
        var first = order.Lines[0];
        var other = order.Lines[1];
        var sibling = new WholesalerFinalLine(null, first.SupplierVariantId!.Value, "A", "Otra línea de A", 3m, 10000m, 19m);
        order.ApplyWholesalerApproval([FinalOf(first), FinalOf(other), sibling], Now);
        var added = order.Lines[2];
        var version = order.Version;
        var variant = Guid.CreateVersion7();

        order.LinkSupplierProduct(first.Id, variant, created: true, NoOwnVariants, Now.AddMinutes(5));

        Assert.Equal((variant, true), (first.VariantId!.Value, first.CreatedInCatalog));
        Assert.Equal((variant, false), (added.VariantId!.Value, added.CreatedInCatalog));
        Assert.Null(other.VariantId);
        Assert.Equal(version + 1, order.Version);
        Assert.Equal(Now.AddMinutes(5), order.UpdatedAt);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
    }

    [Fact]
    public void LinkingALineThatAlreadyHasAProductChangesNothing()
    {
        var order = SentLinkedOrder([LinkedLine(code: "A")]);
        order.ApplyWholesalerApproval([FinalOf(order.Lines[0])], Now);
        var line = order.Lines[0];
        var existing = Guid.CreateVersion7();
        order.LinkLineToCatalog(line.Id, existing, created: false);
        var (version, updatedAt) = (order.Version, order.UpdatedAt);

        order.LinkSupplierProduct(line.Id, Guid.CreateVersion7(), created: true, new HashSet<Guid> { existing }, Now.AddMinutes(5));

        Assert.Equal((existing, false), (line.VariantId!.Value, line.CreatedInCatalog));
        Assert.Equal((version, updatedAt), (order.Version, order.UpdatedAt));
    }

    [Fact]
    public void LinkingDoesNotTouchASiblingThatAlreadyHasAProduct()
    {
        var order = SentLinkedOrder([LinkedLine(code: "A")]);
        var first = order.Lines[0];
        var sibling = new WholesalerFinalLine(null, first.SupplierVariantId!.Value, "A", "Otra línea de A", 3m, 10000m, 19m);
        order.ApplyWholesalerApproval([FinalOf(first), sibling], Now);
        var siblingLine = order.Lines[1];
        var existing = Guid.CreateVersion7();
        order.LinkLineToCatalog(siblingLine.Id, existing, created: false);

        order.LinkSupplierProduct(first.Id, Guid.CreateVersion7(), created: false, new HashSet<Guid> { existing }, Now);

        Assert.Equal(existing, siblingLine.VariantId);
    }

    [Fact]
    public void ReceivingWithUnlinkedLinesIsLinesUnlinkedAndChangesNothing()
    {
        var order = Confirmed([LinkedLine()]);
        var version = order.Version;

        AssertCode("purchases.order.lines_unlinked", () => order.Receive(MemberId, Now));

        Assert.Equal((PurchaseOrderStatus.Confirmed, version), (order.Status, order.Version));
    }

    [Fact]
    public void TheWarehouseReceivesAnOrderWithUnlinkedLines()
    {
        var order = Confirmed([LinkedLine()]);

        order.ReceiveFromWarehouse(MemberId, Now);

        Assert.Equal(PurchaseOrderStatus.Received, order.Status);
        Assert.Null(order.Lines[0].VariantId);
    }
}
