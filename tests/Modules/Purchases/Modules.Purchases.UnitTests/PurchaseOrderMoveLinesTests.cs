using Modules.Purchases.Domain;
using static Modules.Purchases.UnitTests.PurchaseOrderTestData;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 619, CA-5: separar corrige las líneas de una orden confirmada cuya recepción no ha empezado. Cambia sólo la variante propia
/// de las líneas de ese origen en ese producto, sin tocar cantidades ni costos, y sube la versión una vez.
/// </summary>
public sealed class PurchaseOrderMoveLinesTests
{
    // Tres líneas confirmadas, más una hermana de la primera (otro renglón del mismo producto del proveedor), todas en `from`.
    private static (PurchaseOrder Order, Guid From) ConfirmedWithLinesOn()
    {
        var order = SentLinkedOrder([LinkedLine(code: "A"), LinkedLine(code: "B"), LinkedLine(code: "C")]);
        var sibling = new WholesalerFinalLine(null, order.Lines[0].SupplierVariantId!.Value, "A", "Otro renglón de A", 3m, 9000m, 19m);
        Assert.True(order.ApplyWholesalerApproval([.. order.Lines.Select(line => FinalOf(line)), sibling], Now));
        var from = Guid.CreateVersion7();
        foreach (var line in order.Lines)
        {
            Assert.True(order.LinkLineToCatalog(line.Id, from, created: line.Id == order.Lines[0].Id));
        }

        return (order, from);
    }

    [Fact]
    public void OnlyTheLinesOfThatSupplierProductAndVariantMove()
    {
        var (order, from) = ConfirmedWithLinesOn();
        var target = Guid.CreateVersion7();
        var movedSupplierVariant = order.Lines[0].SupplierVariantId!.Value;
        var before = order.Lines.Select(line => (line.Quantity, line.UnitCost, line.ConfirmedQuantity, line.ConfirmedUnitCost)).ToList();
        var version = order.Version;

        var changed = order.MoveLinesToVariants(from, new Dictionary<Guid, Guid> { [movedSupplierVariant] = target }, Now.AddHours(1));

        Assert.True(changed);
        Assert.Equal(version + 1, order.Version);
        Assert.Equal(Now.AddHours(1), order.UpdatedAt);
        // La línea del origen y su hermana se mueven y dejan de contarse como «creadas»; las demás se quedan donde estaban.
        var moved = order.Lines.Where(line => line.SupplierVariantId == movedSupplierVariant).ToList();
        Assert.Equal(2, moved.Count);
        Assert.All(moved, line => Assert.Equal((target, false), (line.VariantId!.Value, line.CreatedInCatalog)));
        Assert.All(order.Lines.Where(line => line.SupplierVariantId != movedSupplierVariant), line => Assert.Equal(from, line.VariantId));
        // Ni cantidades ni costos cambian.
        Assert.Equal(
            before,
            order.Lines.Select(line => (line.Quantity, line.UnitCost, line.ConfirmedQuantity, line.ConfirmedUnitCost)).ToList());
    }

    // G-1: el mayorista se eliminó; la orden Confirmed conserva estado y líneas con su supplierVariantId y también se corrige.
    [Fact]
    public void AConfirmedOrderWhoseWholesalerWasReleasedIsCorrected()
    {
        var (order, from) = ConfirmedWithLinesOn();
        Assert.True(order.ReleaseSupplierTenant(Now.AddMinutes(30)));
        Assert.False(order.IsLinked);
        var target = Guid.CreateVersion7();
        var movedSupplierVariant = order.Lines[0].SupplierVariantId!.Value;

        var changed = order.MoveLinesToVariants(from, new Dictionary<Guid, Guid> { [movedSupplierVariant] = target }, Now.AddHours(1));

        Assert.True(changed);
        Assert.All(
            order.Lines.Where(line => line.SupplierVariantId == movedSupplierVariant),
            line => Assert.Equal(target, line.VariantId!.Value));
    }

    [Fact]
    public void AnOrderThatIsNotConfirmedDoesNotChange()
    {
        var (order, from) = ConfirmedWithLinesOn();
        order.Receive(MemberId, Now.AddHours(1));
        var target = Guid.CreateVersion7();
        var (version, updatedAt) = (order.Version, order.UpdatedAt);

        var changed = order.MoveLinesToVariants(
            from, new Dictionary<Guid, Guid> { [order.Lines[0].SupplierVariantId!.Value] = target }, Now.AddHours(2));

        Assert.False(changed);
        Assert.Equal((version, updatedAt), (order.Version, order.UpdatedAt));
        Assert.All(order.Lines, line => Assert.Equal(from, line.VariantId));
        Assert.Empty(order.UnlinkedLines(new HashSet<Guid> { from }));
    }

    [Fact]
    public void WithoutMatchingLinesTheVersionStays()
    {
        var (order, from) = ConfirmedWithLinesOn();
        var version = order.Version;

        // Otro origen, u otra variante de partida: ninguna línea coincide en las dos.
        var otherSource = order.Lines.Select(line => line.SupplierVariantId!.Value).Distinct().ToList();
        Assert.False(order.MoveLinesToVariants(from, new Dictionary<Guid, Guid> { [Guid.CreateVersion7()] = Guid.CreateVersion7() }, Now));
        Assert.False(order.MoveLinesToVariants(
            Guid.CreateVersion7(), new Dictionary<Guid, Guid> { [otherSource[0]] = Guid.CreateVersion7() }, Now));

        Assert.Equal(version, order.Version);
        Assert.All(order.Lines, line => Assert.Equal(from, line.VariantId));
    }
}
