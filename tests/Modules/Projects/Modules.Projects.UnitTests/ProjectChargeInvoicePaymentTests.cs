using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 635), paso 1: las reglas de la factura a mano y del pago de un cobro (CA-1, CA-2 y CA-3). Los esperados son
/// literales: el Anticipo de la siembra de la 631 (base 4000000), la factura <c>FV-1024</c> del 2026-12-20 y el pago del 2026-12-21. «Hoy» es
/// 2026-12-22 y se pasa a la regla, que no mira ningún reloj.</summary>
public sealed class ProjectChargeInvoicePaymentTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 23, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly DateOnly IssuedOn = new(2026, 12, 20);
    private static readonly DateOnly PaidOn = new(2026, 12, 21);

    // Tarjeta 817: el responsable del proyecto cuando el cobro quedó facturado.
    private static readonly Guid Ana = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly Guid Beto = Guid.Parse("01900000-0000-7000-8000-0000000000a3");

    private static ProjectCharge Marked() =>
        ProjectCharge.Mark(
            TenantId, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "USD", new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m),
            AdvanceMilestone, Lina, Now);

    private static ProjectCharge Voided()
    {
        var charge = Marked();
        charge.Void("Se marcó por error", InvoiceGates.Of(), Later);
        return charge;
    }

    private static ProjectCharge Invoiced()
    {
        var charge = Marked();
        charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
        return charge;
    }

    private static ProjectCharge Paid()
    {
        var charge = Invoiced();
        charge.SetPayment(PaidOn, "Transferencia", Today, Later);
        return charge;
    }

    private static string CodeOf(Action action) => Assert.Throws<ProjectsDomainException>(action).Code;

    [Fact]
    public void InvoicingKeepsTheResponsibleOfThatMoment()
    {
        var charge = Marked();
        Assert.Null(charge.InvoicedResponsibleMemberId);

        charge.SetInvoice("FV-1024", IssuedOn, Ana, InvoiceGates.Of(preInvoice: false), Now);

        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
    }

    [Fact]
    public void CorrectingTheInvoiceKeepsTheResponsible()
    {
        var charge = Marked();
        var gate = InvoiceGates.Of(preInvoice: false);
        charge.SetInvoice("FV-1024", IssuedOn, Ana, gate, Now);

        var otherNumber = charge.SetInvoice("FV-1025", IssuedOn, Beto, gate, Later);
        var otherDate = charge.SetInvoice("FV-1025", new DateOnly(2026, 12, 19), Beto, gate, Later);
        var same = charge.SetInvoice("FV-1025", new DateOnly(2026, 12, 19), Beto, gate, Later);

        Assert.Equal([ProjectInvoiceField.Number], otherNumber);
        Assert.Equal([ProjectInvoiceField.IssuedOn], otherDate);
        Assert.Empty(same);
        Assert.Equal(4, charge.Version);
        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
    }

    [Fact]
    public void PayingAndRemovingThePaymentKeepTheResponsible()
    {
        var charge = Marked();
        charge.SetInvoice("FV-1024", IssuedOn, Ana, InvoiceGates.Of(preInvoice: false), Now);

        charge.SetPayment(PaidOn, "Transferencia", Today, Later);
        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
        charge.SetPayment(IssuedOn, "Efectivo", Today, Later);
        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
        charge.RemovePayment(advanceInUse: false, Later);
        Assert.Equal(Ana, charge.InvoicedResponsibleMemberId);
    }

    [Fact]
    public void RemovingTheInvoiceReleasesTheResponsibleAndTheNextInvoiceTakesTheNewOne()
    {
        var charge = Marked();
        var gate = InvoiceGates.Of(preInvoice: false);
        charge.SetInvoice("FV-1024", IssuedOn, Ana, gate, Now);

        charge.RemoveInvoice("Número mal digitado", Later);
        Assert.Null(charge.InvoicedResponsibleMemberId);
        charge.SetInvoice("FV-1025", IssuedOn, Beto, gate, Later);

        Assert.Equal(Beto, charge.InvoicedResponsibleMemberId);
    }

    [Fact]
    public void InvoicingWithoutAResponsibleIsRejectedBeforeTouchingAnything()
    {
        var charge = Marked();

        Assert.Throws<ArgumentException>(
            () => charge.SetInvoice("FV-1024", IssuedOn, Guid.Empty, InvoiceGates.Of(preInvoice: false), Later));

        Assert.Equal((ProjectChargeStatus.Confirmed, 1L, null), (charge.Status, charge.Version, charge.InvoiceNumber));
    }

    [Fact]
    public void AConfirmedChargeIsInvoicedByHand()
    {
        var charge = Marked();

        var changed = charge.SetInvoice("  FV-1024  ", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later);

        Assert.Equal(
            [
                ProjectInvoiceField.Status,
                ProjectInvoiceField.Number,
                ProjectInvoiceField.IssuedOn,
                ProjectInvoiceField.Source,
                ProjectInvoiceField.InvoicedResponsible,
            ],
            changed);
        Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        Assert.Equal("FV-1024", charge.InvoiceNumber);
        Assert.Equal(IssuedOn, charge.InvoiceIssuedOn);
        Assert.Equal(ProjectInvoiceSource.Manual, charge.InvoiceSource);
        Assert.Equal(2, charge.Version);
        Assert.Equal(Later, charge.UpdatedAt);
        Assert.Null(charge.InvoiceRemovedReason);
        Assert.Null(charge.InvoiceRemovedAt);
    }

    [Fact]
    public void CorrectingTheInvoiceReplacesItAndTheSameOneChangesNothing()
    {
        var charge = Invoiced();

        var same = charge.SetInvoice(" FV-1024 ", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later);
        var otherNumber = charge.SetInvoice("FV-1025", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later);
        var otherDate = charge.SetInvoice("FV-1025", new DateOnly(2026, 12, 19), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later.AddHours(1));

        Assert.Empty(same);
        Assert.Equal([ProjectInvoiceField.Number], otherNumber);
        Assert.Equal([ProjectInvoiceField.IssuedOn], otherDate);
        Assert.Equal("FV-1025", charge.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 12, 19), charge.InvoiceIssuedOn);
        Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        Assert.Equal(4, charge.Version);
        Assert.Equal(Later.AddHours(1), charge.UpdatedAt);
    }

    [Fact]
    public void TheSameInvoiceDoesNotTouchTheVersion()
    {
        var charge = Invoiced();

        Assert.Empty(charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later));

        Assert.Equal(2, charge.Version);
        Assert.Equal(Now, charge.UpdatedAt);
    }

    [Fact]
    public void RemovingTheInvoiceKeepsTheReasonAndIsChargeableAgain()
    {
        var charge = Invoiced();

        charge.RemoveInvoice("  Número mal digitado  ", Later);

        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.Null(charge.InvoiceNumber);
        Assert.Null(charge.InvoiceIssuedOn);
        Assert.Null(charge.InvoiceSource);
        Assert.Equal("Número mal digitado", charge.InvoiceRemovedReason);
        Assert.Equal(Later, charge.InvoiceRemovedAt);
        Assert.Equal(3, charge.Version);
        Assert.Equal(Later, charge.UpdatedAt);
        charge.Void("Se marcó por error", InvoiceGates.Of(), Later.AddHours(1));
        Assert.Equal(ProjectChargeStatus.Voided, charge.Status);
    }

    [Fact]
    public void OnlyAnInvoicedChargeIsPaid()
    {
        var confirmed = Marked();
        var voided = Voided();
        var invoiced = Invoiced();

        var onConfirmed = CodeOf(() => confirmed.SetPayment(PaidOn, null, Today, Later));
        var onVoided = CodeOf(() => voided.SetPayment(PaidOn, null, Today, Later));
        var changed = invoiced.SetPayment(PaidOn, "  Transferencia  ", Today, Later);

        Assert.Equal("projects.charge.not_invoiced", onConfirmed);
        Assert.Equal("projects.charge.not_invoiced", onVoided);
        Assert.Equal(ProjectChargeStatus.Confirmed, confirmed.Status);
        Assert.Equal(1, confirmed.Version);
        Assert.True(changed);
        Assert.Equal(ProjectChargeStatus.Paid, invoiced.Status);
        Assert.Equal(PaidOn, invoiced.PaidOn);
        Assert.Equal("Transferencia", invoiced.PaymentNote);
        Assert.Equal(3, invoiced.Version);
        Assert.Equal(Later, invoiced.UpdatedAt);
    }

    [Fact]
    public void CorrectingThePaymentReplacesItAndTheSameOneChangesNothing()
    {
        var charge = Paid();

        var same = charge.SetPayment(PaidOn, "Transferencia", Today, Later.AddHours(1));
        var otherDate = charge.SetPayment(new DateOnly(2026, 12, 20), "Transferencia", Today, Later.AddHours(2));
        var blankNote = charge.SetPayment(new DateOnly(2026, 12, 20), "   ", Today, Later.AddHours(3));

        Assert.False(same);
        Assert.True(otherDate);
        Assert.True(blankNote);
        Assert.Equal(ProjectChargeStatus.Paid, charge.Status);
        Assert.Equal(new DateOnly(2026, 12, 20), charge.PaidOn);
        Assert.Null(charge.PaymentNote);
        Assert.Equal(5, charge.Version);
        Assert.Equal(Later.AddHours(3), charge.UpdatedAt);
    }

    [Fact]
    public void APaymentAfterTodayFailsInPaidOn()
    {
        var charge = Invoiced();

        var error = Assert.Throws<ProjectsDomainException>(() => charge.SetPayment(Today.AddDays(1), null, Today, Later));

        Assert.Equal("validation.failed", error.Code);
        Assert.Equal(["PaidOn"], error.FieldErrors.Keys);
        Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        Assert.Null(charge.PaidOn);
        Assert.Equal(2, charge.Version);
        // El día de hoy pasa.
        Assert.True(charge.SetPayment(Today, null, Today, Later));
        Assert.Equal(Today, charge.PaidOn);
    }

    [Fact]
    public void TheStateIsCheckedBeforeTheDate()
    {
        var charge = Marked();

        Assert.Equal("projects.charge.not_invoiced", CodeOf(() => charge.SetPayment(Today.AddDays(1), null, Today, Later)));
    }

    [Fact]
    public void APaidChargeKeepsItsInvoice()
    {
        var charge = Paid();

        var onSet = CodeOf(() => charge.SetInvoice("FV-1025", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later));
        var onRemove = CodeOf(() => charge.RemoveInvoice("Número mal digitado", Later));

        Assert.Equal("projects.charge.paid", onSet);
        Assert.Equal("projects.charge.paid", onRemove);
        Assert.Equal("FV-1024", charge.InvoiceNumber);
        Assert.Equal(3, charge.Version);

        charge.RemovePayment(advanceInUse: false, Later.AddHours(1));

        Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        Assert.Null(charge.PaidOn);
        Assert.Null(charge.PaymentNote);
        Assert.Equal("FV-1024", charge.InvoiceNumber);
        Assert.Equal(IssuedOn, charge.InvoiceIssuedOn);
        Assert.Equal(4, charge.Version);
        charge.RemoveInvoice("Número mal digitado", Later.AddHours(2));
        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
    }

    [Fact]
    public void RemovingAPaymentThatIsNotThereChangesNothing()
    {
        var invoiced = Invoiced();
        var confirmed = Marked();
        var voided = Voided();

        var changed = invoiced.RemovePayment(advanceInUse: false, Later);

        Assert.False(changed);
        Assert.Equal(ProjectChargeStatus.Invoiced, invoiced.Status);
        Assert.Equal(2, invoiced.Version);
        Assert.Equal("projects.charge.not_invoiced", CodeOf(() => confirmed.RemovePayment(advanceInUse: false, Later)));
        Assert.Equal("projects.charge.not_invoiced", CodeOf(() => voided.RemovePayment(advanceInUse: false, Later)));
    }

    // Tarjeta 655: con el anticipo ya descontado en otro cobro, quitarle el pago dejaría descontando dinero que nadie recibió. El estado se mira
    // primero, así que los otros dos casos responden como siempre.
    [Fact]
    public void ThePaymentOfAnAdvanceInUseIsNotRemoved()
    {
        var charge = Paid();
        var invoiced = Invoiced();
        var confirmed = Marked();

        Assert.Equal("projects.charge.advance_applied", CodeOf(() => charge.RemovePayment(advanceInUse: true, Later.AddHours(1))));
        Assert.Equal((ProjectChargeStatus.Paid, PaidOn, 3L), (charge.Status, charge.PaidOn!.Value, charge.Version));
        Assert.False(invoiced.RemovePayment(advanceInUse: true, Later));
        Assert.Equal("projects.charge.not_invoiced", CodeOf(() => confirmed.RemovePayment(advanceInUse: true, Later)));
    }

    [Fact]
    public void HoldingAPaidAdvanceRaisesItsVersion()
    {
        var charge = Paid();
        var invoiced = Invoiced();

        charge.HoldAsAdvance(Later.AddHours(1));

        Assert.Equal((4L, Later.AddHours(1), ProjectChargeStatus.Paid), (charge.Version, charge.UpdatedAt, charge.Status));
        Assert.Throws<InvalidOperationException>(() => invoiced.HoldAsAdvance(Later));
        Assert.Equal(2, invoiced.Version);
    }

    [Fact]
    public void AVoidedChargeIsNotInvoiced()
    {
        var voided = Voided();
        var confirmed = Marked();

        Assert.Equal("projects.charge.not_confirmed", CodeOf(() => voided.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later)));
        Assert.Equal("projects.charge.not_invoiced", CodeOf(() => confirmed.RemoveInvoice("Número mal digitado", Later)));
        Assert.Equal("projects.charge.not_invoiced", CodeOf(() => voided.RemoveInvoice("Número mal digitado", Later)));
        Assert.Equal(ProjectChargeStatus.Voided, voided.Status);
        Assert.Null(voided.InvoiceNumber);
        Assert.Equal(2, voided.Version);
    }
}
