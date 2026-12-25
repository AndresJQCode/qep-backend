using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El cobro de lo hecho fuera del alcance (tarjeta 668): borrador sin período, siempre con aceptación del cliente y con una nota
/// para él.</summary>
public sealed class OutOfScopeChargeTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly ProjectBillingPayee Payee = new(Guid.CreateVersion7(), new ProjectBillingAccount("Bancolombia", "100", "COP"));

    private static ProjectCharge Draft() =>
        ProjectCharge.StartOutOfScopeDraft(Tenant, ProjectId, 1, "Fuera del alcance cotizado", "COP", null, Now);

    // Confirmar pide horas: el borrador se confirma con una línea.
    private static ProjectCharge Confirmed()
    {
        var charge = Draft();
        var line = new ChargeDraftLine(
            new ClaimedHour(
                Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Filtro", null, Guid.CreateVersion7(), Today, 60, Guid.CreateVersion7()),
            Guid.CreateVersion7(), "Desarrollo", 95_000m, ProjectRateSource.Quoted,
            new ChargeServiceType(Guid.CreateVersion7(), "Consultoría", 19), 19, 95_000m, Late: false, Included: true);
        charge.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(95_000m, 95_000m, 0m, 18_050m), 0m),
            new ProjectChargeIssuer(Payee.CompanyId!.Value, "QCode S.A.S.", true),
            advanceChargeId: null,
            Now);
        return charge;
    }

    private static string CodeOf(Action action) => Assert.Throws<ProjectsDomainException>(action).Code;

    [Fact]
    public void ItIsBornAsADraftWithoutAPeriod()
    {
        var charge = Draft();

        Assert.Equal(ProjectChargeKind.OutOfScope, charge.Kind);
        Assert.Equal(ProjectChargeStatus.Draft, charge.Status);
        Assert.Equal((0m, 0m), (charge.Base, charge.TaxAmount));
        Assert.Null(charge.PeriodFrom);
        Assert.Null(charge.PeriodTo);
        Assert.True(charge.IsByHours);
    }

    [Fact]
    public void ItAlwaysNeedsAnAcceptedPreInvoice()
    {
        var without = Confirmed();
        var generated = Confirmed();
        generated.GeneratePreInvoice(1, Payee, preInvoiceRequired: false, Now);
        var changesRequested = Confirmed();
        changesRequested.GeneratePreInvoice(2, Payee, preInvoiceRequired: false, Now);
        changesRequested.RespondPreInvoice(ProjectPreInvoiceAnswer.ChangesRequested, "Otra", ProjectPreInvoiceResponder.Member, Now);
        var voided = Confirmed();
        voided.GeneratePreInvoice(3, Payee, preInvoiceRequired: false, Now);
        voided.VoidPreInvoice("Error", InvoiceGates.Of(), Now);

        foreach (var charge in new[] { without, generated, changesRequested, voided })
        {
            Assert.False(charge.CanInvoice(InvoiceGates.Of()));
            Assert.Equal(
                "projects.charge.pre_invoice_not_accepted",
                CodeOf(() => charge.SetInvoice("FV-1", Today, Guid.CreateVersion7(), InvoiceGates.Of(), Now)));
        }

        generated.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
        Assert.NotEmpty(generated.SetInvoice("FV-1", Today, Guid.CreateVersion7(), InvoiceGates.Of(), Now));
        Assert.Equal(ProjectChargeStatus.Invoiced, generated.Status);
    }

    [Fact]
    public void AnotherPreInvoiceCanBeGeneratedWithTheOptionOff()
    {
        var charge = Confirmed();
        charge.GeneratePreInvoice(1, Payee, preInvoiceRequired: false, Now);
        charge.RespondPreInvoice(ProjectPreInvoiceAnswer.ChangesRequested, "Otra", ProjectPreInvoiceResponder.Member, Now);

        var again = charge.GeneratePreInvoice(2, Payee, preInvoiceRequired: false, Now);

        Assert.Equal(2, again.Number);
        var milestone = ProjectCharge.Mark(
            Tenant, ProjectId, 2, ProjectChargeKind.Milestone, "Hito", "COP", new ProjectChargeAmounts(100m, 100m, 0m, 0m),
            Guid.CreateVersion7(), null, Now);
        Assert.Equal(
            "projects.pre_invoice.not_enabled", CodeOf(() => milestone.GeneratePreInvoice(3, Payee, preInvoiceRequired: false, Now)));
    }

    [Fact]
    public void TheNoteIsTrimmedAndAnEmptyOneRemovesIt()
    {
        var charge = Draft();

        Assert.True(charge.SetClientNote("  Filtro por sede  ", Now));
        Assert.Equal("Filtro por sede", charge.ClientNote);
        Assert.False(charge.SetClientNote("Filtro por sede", Now));
        Assert.True(charge.SetClientNote("   ", Now));
        Assert.Null(charge.ClientNote);
        Assert.Equal("projects.charge.not_draft", CodeOf(() => Confirmed().SetClientNote("Nota", Now)));
    }
}
