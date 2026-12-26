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

    private static readonly Guid Ana = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly Guid Beto = Guid.Parse("01900000-0000-7000-8000-0000000000a3");

    private static ProjectCharge Confirmed() => ProjectCharge.Mark(
        Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
        new ProjectChargeAmounts(1_000m, 1_000m, 0m, 190m), Guid.CreateVersion7(), null, Now);

    private static ProjectCharge Marked()
    {
        var charge = Confirmed();
        charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Guid.CreateVersion7(), Now);
        return charge;
    }

    private static string CodeOf(Action action) => Assert.Throws<ProjectsDomainException>(action).Code;

    // Tarjeta 817: el responsable se congela al marcar; repetir la marca no lo cambia y soltar la factura lo suelta.
    [Fact]
    public void TheMarkKeepsTheResponsibleAndRepeatingItDoesNotChangeIt()
    {
        var charge = Confirmed();

        charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Ana, Now);
        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
        Assert.False(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Beto, Later));
        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
        charge.SetPayment(IssuedOn, null, IssuedOn, Now);
        Assert.False(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Beto, Later));

        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
    }

    [Fact]
    public void ReleasingTheInvoiceReleasesTheResponsible()
    {
        var charge = Confirmed();
        charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Ana, Now);

        charge.ReleaseElectronicInvoice("FV-1-123", Later);
        Assert.Null(charge.InvoicedResponsibleMemberId);
        Assert.Throws<ArgumentException>(() => charge.MarkInvoicedElectronically("FV-1-124", IssuedOn, Guid.Empty, Later));
        Assert.Equal((ProjectChargeStatus.Confirmed, 3L), (charge.Status, charge.Version));
        charge.MarkInvoicedElectronically("FV-1-124", IssuedOn, Beto, Later);

        Assert.Equal(Beto, charge.InvoicedResponsibleMemberId);
    }

    [Fact]
    public void ACreatedInvoiceLeavesTheChargeInvoiced()
    {
        var charge = Confirmed();

        var changed = charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Guid.CreateVersion7(), Now);

        Assert.True(changed);
        Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        Assert.Equal(ProjectInvoiceSource.Electronic, charge.InvoiceSource);
        Assert.Equal("FV-1-123", charge.InvoiceNumber);
        Assert.Equal(IssuedOn, charge.InvoiceIssuedOn);
        Assert.Equal(2, charge.Version);

        Assert.False(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Guid.CreateVersion7(), Later));
        Assert.Equal(2, charge.Version);
    }

    [Fact]
    public void APaidChargeWithThatNumberIsNotMarkedAgain()
    {
        var charge = Marked();
        charge.SetPayment(IssuedOn, null, IssuedOn, Now);

        Assert.False(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Guid.CreateVersion7(), Later));
        Assert.Equal(ProjectChargeStatus.Paid, charge.Status);
        Assert.Equal(
            "projects.charge.paid", CodeOf(() => charge.MarkInvoicedElectronically("FV-1-124", IssuedOn, Guid.CreateVersion7(), Later)));
    }

    [Fact]
    public void TheMarkDoesNotAskForThePreInvoiceNorTheOrder()
    {
        var charge = Confirmed();
        var gate = InvoiceGates.Of(preInvoice: true, purchaseOrder: true);

        Assert.False(charge.CanInvoice(gate));
        Assert.True(charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Guid.CreateVersion7(), Now));
    }

    [Fact]
    public void AVoidedOrManuallyInvoicedChargeIsNotMarked()
    {
        var voided = Confirmed();
        voided.Void("Error", InvoiceGates.Of(), Now);
        var manual = Confirmed();
        manual.SetInvoice("FV-9", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(), Now);

        Assert.Equal("projects.charge.not_confirmed", CodeOf(() => voided.MarkInvoicedElectronically("FV-1-123", IssuedOn, Guid.CreateVersion7(), Later)));
        Assert.Equal("projects.charge.invoiced", CodeOf(() => manual.MarkInvoicedElectronically("FV-9", IssuedOn, Guid.CreateVersion7(), Later)));
    }

    // Tarjeta 753: la factura ya se anuló en el proveedor y el cobro todavía no se suelta; no se le puede marcar el pago.
    [Fact]
    public void AChargeWhoseElectronicInvoiceWasAnnulledIsNotPayable()
    {
        var charge = Marked();

        var code = CodeOf(() => charge.EnsureInvoiceInForce(new HashSet<string> { "FV-1-123" }));

        Assert.Equal("projects.charge.not_invoiced", code);
        Assert.Equal((ProjectChargeStatus.Invoiced, "FV-1-123", 2L), (charge.Status, charge.InvoiceNumber, charge.Version));
    }

    [Fact]
    public void OnlyItsOwnElectronicInvoiceStopsThePayment()
    {
        var other = Marked();
        var manual = Confirmed();
        manual.SetInvoice("FV-1-123", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(), Now);
        var paid = Marked();
        paid.SetPayment(IssuedOn, null, IssuedOn, Now);

        other.EnsureInvoiceInForce(new HashSet<string> { "FV-1-999" });
        manual.EnsureInvoiceInForce(new HashSet<string> { "FV-1-123" });
        paid.EnsureInvoiceInForce(new HashSet<string> { "FV-1-123" });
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
        Assert.True(charge.MarkInvoicedElectronically("FV-1-200", IssuedOn, Guid.CreateVersion7(), Later));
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
        manual.SetInvoice("FV-1-123", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(), Now);

        Assert.False(electronic.ReleaseElectronicInvoice("FV-1-999", Later));
        Assert.False(manual.ReleaseElectronicInvoice("FV-1-123", Later));
        Assert.Equal(ProjectChargeStatus.Invoiced, electronic.Status);
        Assert.Equal(ProjectChargeStatus.Invoiced, manual.Status);
    }
}
