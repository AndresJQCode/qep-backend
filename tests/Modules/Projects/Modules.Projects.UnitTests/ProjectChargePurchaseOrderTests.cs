using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La orden de compra del cliente en el cobro (tarjeta 664). El cobro marcado nace en versión 1.</summary>
public sealed class ProjectChargePurchaseOrderTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid Order = Guid.CreateVersion7();
    private static readonly Guid OtherOrder = Guid.CreateVersion7();
    private static readonly DateOnly IssuedOn = new(2026, 12, 20);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    private static ProjectCharge Confirmed() => ProjectCharge.Mark(
        Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
        new ProjectChargeAmounts(1_000m, 1_000m, 0m, 190m), Guid.CreateVersion7(), null, Now);

    private static string CodeOf(Action action) => Assert.Throws<ProjectsDomainException>(action).Code;

    [Fact]
    public void WithTheRequirementOnOnlyAnOrderInForceIsInvoiced()
    {
        var withoutOrder = Confirmed();
        var withVoided = Confirmed();
        withVoided.SetPurchaseOrder(OtherOrder, currentInForce: false, Now);
        var gate = InvoiceGates.Of(purchaseOrder: true, inForce: Order);

        foreach (var charge in new[] { withoutOrder, withVoided })
        {
            var version = charge.Version;
            Assert.False(charge.CanInvoice(gate));
            Assert.Equal("projects.charge.purchase_order_required", CodeOf(() => charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), gate, Now)));
            Assert.Equal((ProjectChargeStatus.Confirmed, version), (charge.Status, charge.Version));
            Assert.Null(charge.InvoiceNumber);
        }

        withoutOrder.SetPurchaseOrder(Order, currentInForce: false, Now);
        Assert.True(withoutOrder.CanInvoice(gate));
        Assert.NotEmpty(withoutOrder.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), gate, Now));
        Assert.Equal(ProjectChargeStatus.Invoiced, withoutOrder.Status);
    }

    [Fact]
    public void WithTheRequirementOffNoOrderIsNeeded()
    {
        var withoutOrder = Confirmed();
        var withVoided = Confirmed();
        withVoided.SetPurchaseOrder(OtherOrder, currentInForce: false, Now);

        foreach (var charge in new[] { withoutOrder, withVoided })
        {
            Assert.NotEmpty(charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(), Now));
        }
    }

    [Fact]
    public void ThePreInvoiceErrorComesFirst()
    {
        var charge = Confirmed();
        var gate = InvoiceGates.Of(preInvoice: true, purchaseOrder: true);

        Assert.Equal("projects.charge.pre_invoice_not_accepted", CodeOf(() => charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), gate, Now)));

        charge.GeneratePreInvoice(1, new ProjectBillingPayee(Guid.CreateVersion7(), null), preInvoiceRequired: true, Now);
        charge.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);

        Assert.Equal("projects.charge.purchase_order_required", CodeOf(() => charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), gate, Now)));
    }

    [Fact]
    public void AnAlreadyInvoicedChargeIsCorrectedWithTheRequirementOn()
    {
        var charge = Confirmed();
        charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(), Now);

        Assert.NotEmpty(charge.SetInvoice("FV-1025", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(purchaseOrder: true), Now));
    }

    [Theory]
    [InlineData(ProjectChargeStatus.Draft, false, null)]
    [InlineData(ProjectChargeStatus.Draft, true, null)]
    [InlineData(ProjectChargeStatus.Confirmed, false, null)]
    [InlineData(ProjectChargeStatus.Confirmed, true, null)]
    [InlineData(ProjectChargeStatus.Invoiced, false, null)]
    [InlineData(ProjectChargeStatus.Invoiced, true, "projects.charge.invoiced")]
    [InlineData(ProjectChargeStatus.Paid, false, null)]
    [InlineData(ProjectChargeStatus.Paid, true, "projects.charge.paid")]
    [InlineData(ProjectChargeStatus.Voided, false, "projects.charge.already_voided")]
    public void TheOrderOfACharge(ProjectChargeStatus status, bool currentInForce, string? error)
    {
        var charge = InStatus(status);
        var version = charge.Version;

        Assert.Equal(error is null, charge.CanSetPurchaseOrder(currentInForce));
        if (error is null)
        {
            Assert.True(charge.SetPurchaseOrder(Order, currentInForce, Now));
            Assert.Equal((Order, version + 1), (charge.PurchaseOrderId, charge.Version));
            Assert.False(charge.SetPurchaseOrder(Order, currentInForce, Now));
            Assert.Equal(version + 1, charge.Version);
        }
        else
        {
            Assert.Equal(error, CodeOf(() => charge.SetPurchaseOrder(Order, currentInForce, Now)));
            Assert.Null(charge.PurchaseOrderId);
            Assert.Equal(version, charge.Version);
        }
    }

    private static ProjectCharge InStatus(ProjectChargeStatus status)
    {
        if (status == ProjectChargeStatus.Draft)
        {
            return ProjectCharge.StartDraft(Tenant, ProjectId, 2, "Horas", "COP", new DateOnly(2026, 12, 1), IssuedOn, null, Now);
        }

        var charge = Confirmed();
        if (status == ProjectChargeStatus.Voided)
        {
            charge.Void("Error", InvoiceGates.Of(), Now);
        }

        if (status is ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid)
        {
            charge.SetInvoice("FV-1", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(), Now);
        }

        if (status == ProjectChargeStatus.Paid)
        {
            charge.SetPayment(IssuedOn, null, IssuedOn, Now);
        }

        return charge;
    }
}
