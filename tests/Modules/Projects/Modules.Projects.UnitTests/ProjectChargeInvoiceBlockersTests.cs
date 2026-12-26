using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Todo lo que impide facturar un cobro, en una sola lista (spec 2026-12-23, tarjeta 676).</summary>
public sealed class ProjectChargeInvoiceBlockersTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid Order = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly ProjectBillingPayee Payee = new(Guid.CreateVersion7(), new ProjectBillingAccount("Bancolombia", "100", "COP"));

    private static ProjectCharge Confirmed() => ProjectCharge.Mark(
        Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
        new ProjectChargeAmounts(1_000m, 1_000m, 0m, 190m), Guid.CreateVersion7(), null, Now);

    private static ProjectCharge OutOfScope()
    {
        var draft = ProjectCharge.StartOutOfScopeDraft(Tenant, ProjectId, 2, "Fuera del alcance cotizado", "COP", null, Now);
        var line = new ChargeDraftLine(
            new ClaimedHour(
                Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Filtro", null, Guid.CreateVersion7(), Today, 60, Guid.CreateVersion7()),
            Guid.CreateVersion7(), "Desarrollo", 95_000m, ProjectRateSource.Quoted,
            new ChargeServiceType(Guid.CreateVersion7(), "Consultoría", 19), 19, 95_000m, Late: false, Included: true);
        draft.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(95_000m, 95_000m, 0m, 18_050m), 0m),
            new ProjectChargeIssuer(Payee.CompanyId!.Value, "QCode S.A.S.", true),
            advanceChargeId: null,
            Now);
        return draft;
    }

    [Fact]
    public void BothRequirementsAreToldAtOnce()
    {
        var charge = Confirmed();
        var gate = InvoiceGates.Of(preInvoice: true, purchaseOrder: true, Order);

        Assert.Equal(
            ["projects.charge.pre_invoice_not_accepted", "projects.charge.purchase_order_required"], charge.InvoiceBlockers(gate));
        Assert.False(charge.CanInvoice(gate));
    }

    [Fact]
    public void AnOutOfScopeChargeIsBlockedWithTheOptionOff()
    {
        Assert.Equal(["projects.charge.pre_invoice_not_accepted"], OutOfScope().InvoiceBlockers(InvoiceGates.Of()));
    }

    [Fact]
    public void AVoidedOrderStillBlocks()
    {
        var charge = Confirmed();
        charge.SetPurchaseOrder(Order, currentInForce: false, Now);

        Assert.Equal(["projects.charge.purchase_order_required"], charge.InvoiceBlockers(InvoiceGates.Of(purchaseOrder: true)));
        Assert.Empty(charge.InvoiceBlockers(InvoiceGates.Of(purchaseOrder: true, inForce: Order)));
    }

    [Fact]
    public void ALiveElectronicInvoiceIsToldFirst()
    {
        var charge = Confirmed();
        var gate = InvoiceGates.Of(preInvoice: true) with { LiveElectronicInvoices = new HashSet<Guid> { charge.Id } };

        Assert.Equal(
            ["projects.charge.invoice_electronic", "projects.charge.pre_invoice_not_accepted"], charge.InvoiceBlockers(gate));
    }

    [Fact]
    public void ALiveElectronicInvoiceStopsVoidingAndTheManualInvoice()
    {
        var charge = Confirmed();
        var gate = InvoiceGates.Of() with { LiveElectronicInvoices = new HashSet<Guid> { charge.Id } };

        var voiding = Assert.Throws<ProjectsDomainException>(() => charge.Void("Error", gate, Now));
        var writing = Assert.Throws<ProjectsDomainException>(() => charge.SetInvoice("FV-1", Today, Guid.CreateVersion7(), gate, Now));

        Assert.False(charge.CanVoid(gate));
        Assert.Equal("projects.charge.invoice_electronic", voiding.Code);
        Assert.Equal("projects.charge.invoice_electronic", writing.Code);
        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.Equal(1, charge.Version);
    }

    [Fact]
    public void ALiveElectronicInvoiceStopsVoidingTheAcceptedPreInvoice()
    {
        var charge = WithPreInvoice(accepted: true);
        var gate = InvoiceGates.Of() with { LiveElectronicInvoices = new HashSet<Guid> { charge.Id } };

        var error = Assert.Throws<ProjectsDomainException>(() => charge.VoidPreInvoice("Error", gate, Now));

        Assert.False(charge.CanVoidPreInvoice(gate));
        Assert.Equal("projects.charge.invoice_electronic", error.Code);
        Assert.Equal(ProjectPreInvoiceStatus.Accepted, charge.LatestPreInvoice!.Status);
        Assert.Equal((ProjectChargeStatus.Confirmed, 3L), (charge.Status, charge.Version));
    }

    [Fact]
    public void WithoutALiveInvoiceTheAcceptedPreInvoiceIsVoided()
    {
        var charge = WithPreInvoice(accepted: true);
        var gate = InvoiceGates.Of();

        Assert.True(charge.CanVoidPreInvoice(gate));
        charge.VoidPreInvoice("Error", gate, Now);

        Assert.Equal(ProjectPreInvoiceStatus.Voided, charge.LatestPreInvoice!.Status);
        Assert.Equal(4, charge.Version);
    }

    [Fact]
    public void AnUnacceptedPreInvoiceIsVoidedEvenWithALiveInvoice()
    {
        var charge = WithPreInvoice(accepted: false);
        var gate = InvoiceGates.Of() with { LiveElectronicInvoices = new HashSet<Guid> { charge.Id } };

        Assert.True(charge.CanVoidPreInvoice(gate));
        charge.VoidPreInvoice("Error", gate, Now);

        Assert.Equal(ProjectPreInvoiceStatus.Voided, charge.LatestPreInvoice!.Status);
    }

    private static ProjectCharge WithPreInvoice(bool accepted)
    {
        var charge = Confirmed();
        charge.GeneratePreInvoice(7, Payee, preInvoiceRequired: true, Now);
        if (accepted)
        {
            charge.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
        }

        return charge;
    }

    [Theory]
    [InlineData(ProjectChargeStatus.Draft, "projects.charge.not_confirmed")]
    [InlineData(ProjectChargeStatus.Voided, "projects.charge.not_confirmed")]
    [InlineData(ProjectChargeStatus.Invoiced, "projects.charge.invoiced")]
    [InlineData(ProjectChargeStatus.Paid, "projects.charge.paid")]
    public void AChargeThatIsNotConfirmedHasOneReason(ProjectChargeStatus status, string code)
    {
        var charge = InStatus(status);

        // Con las dos exigencias sin cumplir: el estado es el único motivo, no le falta un dato.
        var blockers = charge.InvoiceBlockers(InvoiceGates.Of(preInvoice: true, purchaseOrder: true));

        Assert.Equal([code], blockers);
        Assert.False(charge.CanInvoice(InvoiceGates.Of()));
    }

    private static ProjectCharge InStatus(ProjectChargeStatus status)
    {
        if (status == ProjectChargeStatus.Draft)
        {
            return ProjectCharge.StartDraft(Tenant, ProjectId, 3, "Horas", "COP", new DateOnly(2026, 12, 1), Today, null, Now);
        }

        var charge = Confirmed();
        if (status == ProjectChargeStatus.Voided)
        {
            charge.Void("Error", InvoiceGates.Of(), Now);
            return charge;
        }

        charge.SetInvoice("FV-1", Today, Guid.CreateVersion7(), InvoiceGates.Of(), Now);
        if (status == ProjectChargeStatus.Paid)
        {
            charge.SetPayment(Today, null, Today, Now);
        }

        return charge;
    }
}
