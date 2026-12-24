using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ClientPurchaseOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Project = Guid.CreateVersion7();

    private static ClientPurchaseOrder New(params Guid[] milestones) => ClientPurchaseOrder.Create(
        Tenant,
        Project,
        new ClientPurchaseOrderData(
            "  OC-2026-311 ", new DateOnly(2026, 12, 1), 47_600_000m, "COP", "  ", Guid.CreateVersion7(), "oc.pdf", milestones),
        Now);

    [Fact]
    public void ANewOrderIsInForceWithItsMilestones()
    {
        var milestone = Guid.CreateVersion7();

        var order = New(milestone, milestone);

        Assert.Equal("OC-2026-311", order.Number);
        Assert.True(order.IsInForce);
        Assert.Null(order.Note);
        Assert.Equal(1, order.Version);
        Assert.Equal([milestone], order.MilestoneIds);
        Assert.True(order.CoversMilestone(milestone));
    }

    [Fact]
    public void VoidingKeepsTheReasonAndWhatItCovered()
    {
        var milestone = Guid.CreateVersion7();
        Guid[] charges = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        var order = New(milestone);

        order.Void("  La reemplazó la OC-2026-311  ", charges, Now.AddDays(1));

        Assert.False(order.IsInForce);
        Assert.Equal("La reemplazó la OC-2026-311", order.VoidReason);
        Assert.Equal(Now.AddDays(1), order.VoidedAt);
        Assert.Equal(charges, order.VoidedChargeIds);
        Assert.Equal([milestone], order.MilestoneIds);
        Assert.False(order.CoversMilestone(milestone));
        Assert.Equal(2, order.Version);
    }

    [Fact]
    public void AVoidedOrderIsNotVoidedAgain()
    {
        var order = New();
        order.Void("Error", [], Now);

        var error = Assert.Throws<ProjectsDomainException>(() => order.Void("Otra vez", [], Now.AddDays(1)));

        Assert.Equal("projects.purchase_order.already_voided", error.Code);
        Assert.Equal("Error", order.VoidReason);
        Assert.Equal(2, order.Version);
    }
}
