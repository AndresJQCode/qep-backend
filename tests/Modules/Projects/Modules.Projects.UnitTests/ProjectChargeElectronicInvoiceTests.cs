using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La marca y la suelta de la factura electrónica de un cobro (tarjeta 677, CA-2 y CA-3).</summary>
public sealed class ProjectChargeElectronicInvoiceTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly IssuedOn = new(2026, 12, 23);

    private static ProjectCharge Confirmed() => ProjectCharge.Mark(
        Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
        new ProjectChargeAmounts(1_000m, 1_000m, 0m, 190m), Guid.CreateVersion7(), null, Now);

    private static ProjectCharge Marked()
    {
        var charge = Confirmed();
        charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Now);
        return charge;
    }

    private static string CodeOf(Action action) => Assert.Throws<ProjectsDomainException>(action).Code;

    [Fact]
    public void ACreatedInvoiceLeavesTheChargeInvoiced()
    {
        var charge = Confirmed();

        var changed = charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Now);

        Assert.True(changed);
        Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        Assert.Equal(ProjectInvoiceSource.Electronic, charge.InvoiceSource);
        Assert.Equal("FV-1-123", charge.InvoiceNumber);
        Assert.Equal(IssuedOn, charge.InvoiceIssuedOn);
        Assert.Equal(2, charge.Version);

        Assert.False(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Later));
        Assert.Equal(2, charge.Version);
    }

    [Fact]
    public void APaidChargeWithThatNumberIsNotMarkedAgain()
    {
        var charge = Marked();
        charge.SetPayment(IssuedOn, null, IssuedOn, Now);

        Assert.False(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Later));
        Assert.Equal(ProjectChargeStatus.Paid, charge.Status);
        Assert.Equal(
            "projects.charge.paid", CodeOf(() => charge.MarkInvoicedElectronically("FV-1-124", IssuedOn, Later)));
    }

    [Fact]
    public void TheMarkDoesNotAskForThePreInvoiceNorTheOrder()
    {
        var charge = Confirmed();
        var gate = InvoiceGates.Of(preInvoice: true, purchaseOrder: true);

        Assert.False(charge.CanInvoice(gate));
        Assert.True(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Now));
    }

    [Fact]
    public void AVoidedOrManuallyInvoicedChargeIsNotMarked()
    {
        var voided = Confirmed();
        voided.Void("Error", InvoiceGates.Of(), Now);
        var manual = Confirmed();
        manual.SetInvoice("FV-9", IssuedOn, InvoiceGates.Of(), Now);

        Assert.Equal("projects.charge.not_confirmed", CodeOf(() => voided.MarkInvoicedElectronically("FV-1-123", IssuedOn, Later)));
        Assert.Equal("projects.charge.invoiced", CodeOf(() => manual.MarkInvoicedElectronically("FV-9", IssuedOn, Later)));
    }

    [Fact]
    public void ReleasingLeavesItBillableWithItsReason()
    {
        var charge = Marked();

        var released = charge.ReleaseElectronicInvoice("FV-1-123", Later);

        Assert.True(released);
        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.Null(charge.InvoiceNumber);
        Assert.Null(charge.InvoiceIssuedOn);
        Assert.Null(charge.InvoiceSource);
        Assert.Equal("Factura electrónica FV-1-123 anulada.", charge.InvoiceRemovedReason);
        Assert.Equal(Later, charge.InvoiceRemovedAt);
        Assert.True(charge.MarkInvoicedElectronically("FV-1-200", IssuedOn, Later));
    }

    [Fact]
    public void APaidChargeIsNotReleased()
    {
        var charge = Marked();
        charge.SetPayment(IssuedOn, null, IssuedOn, Now);

        Assert.Equal("projects.charge.paid", CodeOf(() => charge.ReleaseElectronicInvoice("FV-1-123", Later)));
        Assert.Equal("projects.charge.paid", CodeOf(() => charge.EnsureElectronicInvoiceReleasable("FV-1-123")));
        Assert.Equal(ProjectChargeStatus.Paid, charge.Status);
    }

    [Fact]
    public void AnotherNumberReleasesNothing()
    {
        var electronic = Marked();
        var manual = Confirmed();
        manual.SetInvoice("FV-1-123", IssuedOn, InvoiceGates.Of(), Now);

        Assert.False(electronic.ReleaseElectronicInvoice("FV-1-999", Later));
        Assert.False(manual.ReleaseElectronicInvoice("FV-1-123", Later));
        Assert.Equal(ProjectChargeStatus.Invoiced, electronic.Status);
        Assert.Equal(ProjectChargeStatus.Invoiced, manual.Status);
    }
}
