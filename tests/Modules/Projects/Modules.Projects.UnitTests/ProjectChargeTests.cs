using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 633), paso 1: el cobro (<c>ProjectCharge</c>). Los esperados son los literales de la siembra de la 631
/// (Anticipo: base 4000000, gravada 3000000, exenta 1000000, IVA 570000), no lo que calcula el código.</summary>
public sealed class ProjectChargeTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 23, 9, 30, 0, TimeSpan.Zero);

    private static readonly ProjectChargeAmounts AdvanceAmounts = new(4000000m, 3000000m, 1000000m, 570000m);

    private static ProjectCharge Marked() =>
        ProjectCharge.Mark(
            TenantId, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "USD", AdvanceAmounts, AdvanceMilestone, Lina, Now);

    // Tarjeta 731: el cobro se lleva la base de cada tasa gravada que trae el plan; uno que nace anulado no la lleva.
    [Fact]
    public void MarkingFreezesTheBaseOfEveryRate()
    {
        var charge = ProjectCharge.Mark(
            TenantId, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "USD", AdvanceAmounts, AdvanceMilestone, Lina, Now,
            [new ProjectTaxedBase(19, 2000000m), new ProjectTaxedBase(5, 1000000m)]);

        Assert.Equal([new ProjectTaxedBase(19, 2000000m), new ProjectTaxedBase(5, 1000000m)], charge.TaxedBases);
    }

    [Fact]
    public void AChargeBornVoidedKeepsNoBreakdown() =>
        Assert.Null(
            ProjectCharge.BornVoided(TenantId, ProjectId, 1, "Anticipo", "USD", AdvanceAmounts, AdvanceMilestone, Lina, "Error", Now)
                .TaxedBases);

    [Fact]
    public void AMarkedChargeIsConfirmedWithTheFrozenAmounts()
    {
        var charge = Marked();

        Assert.NotEqual(Guid.Empty, charge.Id);
        Assert.Equal(TenantId, charge.TenantId);
        Assert.Equal(ProjectId, charge.ProjectId);
        Assert.Equal(1, charge.Number);
        Assert.Equal(ProjectChargeKind.Milestone, charge.Kind);
        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.Equal(1, charge.Version);
        Assert.Equal("Anticipo", charge.Concept);
        Assert.Equal("USD", charge.Currency);
        Assert.Equal(4000000m, charge.Base);
        Assert.Equal(3000000m, charge.TaxableBase);
        Assert.Equal(1000000m, charge.ExemptBase);
        Assert.Equal(570000m, charge.TaxAmount);
        Assert.Equal(4570000m, charge.Total);
        Assert.Equal(AdvanceMilestone, charge.MilestoneId);
        Assert.Equal(Lina, charge.CreatedByMemberId);
        Assert.Null(charge.VoidReason);
        Assert.Null(charge.VoidedAt);
        Assert.Equal(Now, charge.CreatedAt);
        Assert.Equal(Now, charge.UpdatedAt);
    }

    // Tarjeta 802: un cobro que nace anulado no es uno que se marcó y después se anuló.
    [Fact]
    public void OnlyAChargeBornVoidedWasBornVoided()
    {
        var voidedLater = Marked();
        voidedLater.Void("Cobro duplicado", InvoiceGates.Of(), Later);

        Assert.True(
            ProjectCharge.BornVoided(TenantId, ProjectId, 1, "Anticipo", "USD", AdvanceAmounts, AdvanceMilestone, Lina, "No se cobra", Now)
                .WasBornVoided);
        Assert.False(voidedLater.WasBornVoided);
        Assert.False(Marked().WasBornVoided);
    }

    // Tarjeta 802: al entregar una fase se vuelve a cobrar un hito anulado después de marcado, no uno anulado sin cobrarlo. El marcado es el
    // 22 y la anulación el 23: con la misma hora los dos casos serían iguales.
    [Theory]
    [InlineData("Confirmed", false)]
    [InlineData("Invoiced", false)]
    [InlineData("Paid", false)]
    [InlineData("Voided", true)]
    [InlineData("BornVoided", false)]
    public void OnlyAChargeVoidedAfterBeingMarkedIsChargedAgainOnAnEvent(string state, bool charged)
    {
        var charge = state == "BornVoided"
            ? ProjectCharge.BornVoided(TenantId, ProjectId, 1, "Anticipo", "USD", AdvanceAmounts, AdvanceMilestone, Lina, "No se cobra", Now)
            : Marked();
        if (state is "Invoiced" or "Paid")
        {
            charge.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Lina, InvoiceGates.Of(preInvoice: false), Later);
        }

        if (state == "Paid")
        {
            charge.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Later);
        }

        if (state == "Voided")
        {
            charge.Void("Cobro duplicado", InvoiceGates.Of(), Later);
        }

        Assert.Equal(charged, charge.CanChargeOnEvent);
    }

    // Tarjeta 804: un hecho (entregar una fase o cerrar) cobra el hito que no tiene un cobro vivo, con la regla de la entrega.
    [Theory]
    [InlineData(null, true)]
    [InlineData("Confirmed", false)]
    [InlineData("Invoiced", false)]
    [InlineData("Paid", false)]
    [InlineData("Voided", true)]
    [InlineData("BornVoided", false)]
    public void AnEventChargesWhatHasNoLiveCharge(string? state, bool charged)
    {
        var charge = state switch
        {
            null => null,
            "BornVoided" => ProjectCharge.BornVoided(
                TenantId, ProjectId, 1, "Anticipo", "USD", AdvanceAmounts, AdvanceMilestone, Lina, "No se cobra", Now),
            _ => Marked(),
        };
        if (state is "Invoiced" or "Paid")
        {
            charge!.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Lina, InvoiceGates.Of(preInvoice: false), Later);
        }

        if (state == "Paid")
        {
            charge!.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Later);
        }

        if (state == "Voided")
        {
            charge!.Void("Cobro duplicado", InvoiceGates.Of(), Later);
        }

        Assert.Equal(charged, ProjectCharge.IsChargedOnEvent(charge));
    }

    /// <summary>Tarjeta 687: qué permite el cobro lo dice el cobro, y de ahí lo leen sus métodos y el composer. Los esperados son literales por
    /// estado (orden: anular, facturar, corregir factura, quitar factura, marcar pago, corregir pago, quitar pago, cobrar de nuevo). El borrador y
    /// la factura electrónica no se pueden crear todavía con el agregado: esta última la cubre por HTTP <c>AnElectronicInvoiceIsNotTouchedByHand</c>.</summary>
    [Fact]
    public void TheChargeSaysWhatItAllowsInEachState()
    {
        var confirmed = Marked();
        var invoiced = Marked();
        invoiced.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later);
        var paid = Marked();
        paid.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later);
        paid.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Later);
        var voided = Marked();
        voided.Void("Cobro duplicado", InvoiceGates.Of(), Later);

        Assert.Equal([true, true, false, false, false, false, false, false], Allowed(confirmed));
        Assert.Equal([false, false, true, true, true, false, false, false], Allowed(invoiced));
        Assert.Equal([false, false, false, false, false, true, true, false], Allowed(paid));
        Assert.Equal([false, false, false, false, false, false, false, true], Allowed(voided));
    }

    private static bool[] Allowed(ProjectCharge charge) =>
    [
        charge.CanVoid(InvoiceGates.Of()),
        charge.CanInvoice(InvoiceGates.Of(preInvoice: false)),
        charge.CanEditInvoice,
        charge.CanRemoveInvoice,
        charge.CanMarkPaid,
        charge.CanEditPayment,
        charge.CanRemovePayment,
        charge.CanChargeAgain,
    ];

    [Fact]
    public void AVoidedMilestoneIsBornVoidedWithItsReason()
    {
        var charge = ProjectCharge.BornVoided(
            TenantId, ProjectId, 2, "Entrega de Descubrimiento", "USD", new ProjectChargeAmounts(5000000m, 5000000m, 0m, 950000m),
            AdvanceMilestone, Lina, "  Se marcó por error  ", Now);

        Assert.Equal(ProjectChargeStatus.Voided, charge.Status);
        Assert.Equal(ProjectChargeKind.Milestone, charge.Kind);
        Assert.Equal("Se marcó por error", charge.VoidReason);
        Assert.Equal(charge.CreatedAt, charge.VoidedAt);
        Assert.Equal(Now, charge.VoidedAt);
        Assert.Equal(2, charge.Number);
        Assert.Equal(5950000m, charge.Total);
        Assert.Equal(AdvanceMilestone, charge.MilestoneId);
    }

    [Fact]
    public void VoidingKeepsTheReasonAndRaisesTheVersion()
    {
        var charge = Marked();

        charge.Void("  Cobro duplicado  ", InvoiceGates.Of(), Later);

        Assert.Equal(ProjectChargeStatus.Voided, charge.Status);
        Assert.Equal("Cobro duplicado", charge.VoidReason);
        Assert.Equal(Later, charge.VoidedAt);
        Assert.Equal(Later, charge.UpdatedAt);
        Assert.Equal(2, charge.Version);
        Assert.Equal(Now, charge.CreatedAt);
    }

    [Fact]
    public void VoidingTwiceIsAlreadyVoided()
    {
        var charge = Marked();
        charge.Void("Cobro duplicado", InvoiceGates.Of(), Later);

        var error = Assert.Throws<ProjectsDomainException>(() => charge.Void("Otro motivo", InvoiceGates.Of(), Later.AddHours(1)));

        Assert.Equal("projects.charge.already_voided", error.Code);
        Assert.Equal("Cobro duplicado", charge.VoidReason);
        Assert.Equal(Later, charge.VoidedAt);
        Assert.Equal(2, charge.Version);
    }

    private static ProjectCharge Draft() =>
        ProjectCharge.StartDraft(
            TenantId, ProjectId, 7, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 22), Lina, Now);

    [Fact]
    public void ADraftIsBornExecutedWithItsPeriodAndWithoutAmounts()
    {
        var charge = Draft();

        Assert.Equal(ProjectChargeKind.Executed, charge.Kind);
        Assert.Equal(ProjectChargeStatus.Draft, charge.Status);
        Assert.True(charge.IsOpenDraft);
        Assert.Equal(new DateOnly(2026, 12, 16), charge.PeriodFrom);
        Assert.Equal(new DateOnly(2026, 12, 22), charge.PeriodTo);
        Assert.Equal((0m, 0m, 0m, 0m), (charge.Base, charge.TaxableBase, charge.ExemptBase, charge.TaxAmount));
        Assert.Null(charge.MilestoneId);
        Assert.Equal(7, charge.Number);
        Assert.Equal("Horas trabajadas", charge.Concept);
        Assert.Equal("COP", charge.Currency);
        Assert.Equal(1, charge.Version);
        Assert.False(Marked().IsOpenDraft);
    }

    [Fact]
    public void VoidingADraftIsNotConfirmed()
    {
        var charge = Draft();

        var error = Assert.Throws<ProjectsDomainException>(() => charge.Void("No va", InvoiceGates.Of(), Later));

        Assert.Equal("projects.charge.not_confirmed", error.Code);
        Assert.Equal(ProjectChargeStatus.Draft, charge.Status);
        Assert.Equal(1, charge.Version);
    }
}
