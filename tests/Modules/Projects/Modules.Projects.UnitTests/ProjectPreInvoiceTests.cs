using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La prefactura dentro del cobro (spec 2026-12-23, tarjeta 658). Un cobro marcado nace en versión 1 y la cuenta de cobro es
/// <c>Bancolombia 100 COP</c>.</summary>
public sealed class ProjectPreInvoiceTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid Milestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid CompanyA = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly Guid CompanyB = Guid.Parse("01900000-0000-7000-8000-0000000000d2");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
    private static readonly ProjectBillingAccount Account = new("Bancolombia", "100", "COP");
    private static readonly ProjectBillingPayee Payee = new(CompanyA, Account);
    private static readonly DateOnly IssuedOn = new(2026, 12, 20);

    private static ProjectCharge Marked() =>
        ProjectCharge.Mark(
            Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Milestone, null, Now);

    private static ProjectCharge Draft() =>
        ProjectCharge.StartDraft(
            Tenant, ProjectId, 2, "Horas", "COP", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), null, Now);

    private static ProjectCharge ConfirmedHours(Guid companyId)
    {
        var charge = Draft();
        var line = new ChargeDraftLine(
            new ClaimedHour(
                Guid.CreateVersion7(), Guid.CreateVersion7(), 1, "Talleres", null, Guid.CreateVersion7(), new DateOnly(2026, 12, 10), 60,
                Guid.CreateVersion7()),
            Guid.CreateVersion7(), "Desarrollo", 95_000m, ProjectRateSource.Quoted,
            new ChargeServiceType(Guid.CreateVersion7(), "Consultoría", 19), 19, 95_000m, Late: false, Included: true);
        charge.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(95_000m, 95_000m, 0m, 18_050m), 0m),
            new ProjectChargeIssuer(companyId, "QCode S.A.S.", true),
            advanceChargeId: null,
            Now);
        return charge;
    }

    private static ProjectCharge Generated()
    {
        var charge = Marked();
        charge.GeneratePreInvoice(7, Payee, preInvoiceRequired: true, Now);
        return charge;
    }

    private static ProjectCharge Accepted()
    {
        var charge = Generated();
        charge.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
        return charge;
    }

    private static string CodeOf(Action action) => Assert.Throws<ProjectsDomainException>(action).Code;

    [Fact]
    public void AGeneratedPreInvoiceFreezesTheAccount()
    {
        var charge = Marked();

        var preInvoice = charge.GeneratePreInvoice(7, Payee, preInvoiceRequired: true, Later);

        Assert.Same(preInvoice, charge.LatestPreInvoice);
        Assert.Equal((7L, ProjectPreInvoiceStatus.Generated), (preInvoice.Number, preInvoice.Status));
        Assert.Equal((charge.Id, Tenant, Later), (preInvoice.ChargeId, preInvoice.TenantId, preInvoice.CreatedAt));
        Assert.Equal(Account, preInvoice.BillingAccount);
        Assert.Null(preInvoice.RespondedAt);
        Assert.Null(preInvoice.RespondedBy);
        Assert.Null(preInvoice.Comment);
        Assert.Equal(2, charge.Version);
        Assert.Equal(Later, charge.UpdatedAt);
    }

    [Fact]
    public void WithoutAnAccountItIsGeneratedAndSaysSo()
    {
        var charge = Marked();

        var preInvoice = charge.GeneratePreInvoice(7, new ProjectBillingPayee(CompanyA, null), preInvoiceRequired: true, Later);

        Assert.Null(preInvoice.BillingAccount);
        Assert.Equal(ProjectPreInvoiceStatus.Generated, preInvoice.Status);
    }

    [Fact]
    public void TheAccountOfAnotherCompanyIsNotUsed()
    {
        var charge = ConfirmedHours(CompanyA);
        var ofAnother = new ProjectBillingPayee(CompanyB, Account);

        var preInvoice = charge.GeneratePreInvoice(7, ofAnother, preInvoiceRequired: true, Now);

        Assert.Null(preInvoice.BillingAccount);
        Assert.False(charge.CompletePreInvoiceAccount(ofAnother, Later));
        Assert.Null(preInvoice.BillingAccount);
        Assert.True(charge.CompletePreInvoiceAccount(new ProjectBillingPayee(CompanyA, Account), Later));
        Assert.Equal(Account, preInvoice.BillingAccount);
    }

    [Fact]
    public void AskingForChangesClosesItAndLetsAnotherBeGenerated()
    {
        var charge = Generated();

        charge.RespondPreInvoice(
            ProjectPreInvoiceAnswer.ChangesRequested, "  Falta la orden de compra  ", ProjectPreInvoiceResponder.Member, Later);

        var first = charge.LatestPreInvoice!;
        Assert.Equal(ProjectPreInvoiceStatus.ChangesRequested, first.Status);
        Assert.Equal("Falta la orden de compra", first.Comment);
        Assert.Equal(ProjectPreInvoiceResponder.Member, first.RespondedBy);
        Assert.Equal(Later, first.RespondedAt);
        Assert.Equal(
            "projects.pre_invoice.closed",
            CodeOf(() => charge.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Later)));
        Assert.Equal("projects.pre_invoice.closed", CodeOf(() => charge.VoidPreInvoice("Cobro duplicado", InvoiceGates.Of(), Later)));

        charge.GeneratePreInvoice(8, Payee, preInvoiceRequired: true, Later);

        Assert.Equal(2, charge.PreInvoices.Count);
        Assert.Equal((8L, ProjectPreInvoiceStatus.Generated), (charge.LatestPreInvoice!.Number, charge.LatestPreInvoice.Status));
    }

    [Theory]
    [InlineData(ProjectPreInvoiceResponder.Client)]
    [InlineData(ProjectPreInvoiceResponder.Member)]
    public void TheResponderIsKept(ProjectPreInvoiceResponder responder)
    {
        var charge = Generated();

        charge.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, "  ", responder, Later);

        var preInvoice = charge.LatestPreInvoice!;
        Assert.Equal((ProjectPreInvoiceStatus.Accepted, responder), (preInvoice.Status, preInvoice.RespondedBy!.Value));
        Assert.Null(preInvoice.Comment);
        Assert.Equal(3, charge.Version);
    }

    [Fact]
    public void OnlyOneLivePreInvoiceExists()
    {
        foreach (var charge in new[] { Generated(), Accepted() })
        {
            var version = charge.Version;

            Assert.Equal(
                "projects.pre_invoice.already_generated",
                CodeOf(() => charge.GeneratePreInvoice(8, Payee, preInvoiceRequired: true, Later)));
            Assert.Equal((1, version), (charge.PreInvoices.Count, charge.Version));
        }

        var withoutTheOption = Marked();

        Assert.Equal(
            "projects.pre_invoice.not_enabled",
            CodeOf(() => withoutTheOption.GeneratePreInvoice(8, Payee, preInvoiceRequired: false, Later)));
        Assert.False(withoutTheOption.CanGeneratePreInvoice(preInvoiceRequired: false));
        Assert.True(withoutTheOption.CanGeneratePreInvoice(preInvoiceRequired: true));
        Assert.Empty(withoutTheOption.PreInvoices);
    }

    [Fact]
    public void OnlyAConfirmedChargeGetsOne()
    {
        var voided = Marked();
        voided.Void("Se marcó por error", InvoiceGates.Of(), Now);
        var invoiced = Marked();
        invoiced.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
        var paid = Marked();
        paid.SetInvoice("FV-1025", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
        paid.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Now);

        foreach (var (charge, code) in new[]
        {
            (Draft(), "projects.charge.not_confirmed"),
            (voided, "projects.charge.not_confirmed"),
            (invoiced, "projects.charge.invoiced"),
            (paid, "projects.charge.paid"),
        })
        {
            Assert.False(charge.CanGeneratePreInvoice(preInvoiceRequired: true));
            // El estado del cobro va antes que la opción.
            Assert.Equal(code, CodeOf(() => charge.GeneratePreInvoice(7, Payee, preInvoiceRequired: false, Later)));
            Assert.Empty(charge.PreInvoices);
        }
    }

    [Fact]
    public void VoidingTheChargeVoidsItsLivePreInvoice()
    {
        var generated = Generated();
        var accepted = Accepted();
        var changesRequested = Generated();
        changesRequested.RespondPreInvoice(ProjectPreInvoiceAnswer.ChangesRequested, "Otra fecha", ProjectPreInvoiceResponder.Member, Now);

        generated.Void("Cobro duplicado", InvoiceGates.Of(), Later);
        accepted.Void("Cobro duplicado", InvoiceGates.Of(), Later);
        changesRequested.Void("Cobro duplicado", InvoiceGates.Of(), Later);

        foreach (var charge in new[] { generated, accepted })
        {
            var preInvoice = charge.LatestPreInvoice!;
            Assert.Equal(
                (ProjectPreInvoiceStatus.Voided, "Cobro duplicado", Later),
                (preInvoice.Status, preInvoice.VoidReason, preInvoice.VoidedAt!.Value));
        }

        Assert.Equal(ProjectPreInvoiceResponder.Member, accepted.LatestPreInvoice!.RespondedBy);
        Assert.Equal(Now, accepted.LatestPreInvoice.RespondedAt);
        Assert.Equal(ProjectPreInvoiceStatus.ChangesRequested, changesRequested.LatestPreInvoice!.Status);
        Assert.Null(changesRequested.LatestPreInvoice.VoidReason);
    }

    [Fact]
    public void AnAcceptedOneCanBeVoidedUntilTheChargeIsInvoiced()
    {
        var voidable = Accepted();

        voidable.VoidPreInvoice("  Cambió la cuenta  ", InvoiceGates.Of(), Later);

        Assert.Equal(
            (ProjectPreInvoiceStatus.Voided, "Cambió la cuenta"),
            (voidable.LatestPreInvoice!.Status, voidable.LatestPreInvoice.VoidReason));
        Assert.Equal(4, voidable.Version);

        var invoiced = Accepted();
        invoiced.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: true), Later);

        Assert.False(invoiced.CanVoidPreInvoice(InvoiceGates.Of()));
        Assert.Equal("projects.pre_invoice.closed", CodeOf(() => invoiced.VoidPreInvoice("Tarde", InvoiceGates.Of(), Later)));
        Assert.Equal("projects.pre_invoice.closed", CodeOf(() => Marked().VoidPreInvoice("No hay", InvoiceGates.Of(), Later)));
    }

    [Fact]
    public void OnlyAMissingAccountOfAnUnansweredOneIsCompleted()
    {
        var missing = Marked();
        missing.GeneratePreInvoice(7, new ProjectBillingPayee(CompanyA, null), preInvoiceRequired: true, Now);

        Assert.True(missing.CompletePreInvoiceAccount(Payee, Later));

        Assert.Equal(Account, missing.LatestPreInvoice!.BillingAccount);
        Assert.Equal(3, missing.Version);

        var withAccount = Generated();
        var answered = Marked();
        answered.GeneratePreInvoice(7, new ProjectBillingPayee(CompanyA, null), preInvoiceRequired: true, Now);
        answered.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
        var other = new ProjectBillingPayee(CompanyA, new ProjectBillingAccount("Davivienda", "200", "COP"));

        foreach (var (charge, version) in new[] { (withAccount, 2L), (answered, 3L) })
        {
            Assert.False(charge.CompletePreInvoiceAccount(other, Later));
            Assert.Equal(version, charge.Version);
        }

        Assert.Equal(Account, withAccount.LatestPreInvoice!.BillingAccount);
        Assert.Null(answered.LatestPreInvoice!.BillingAccount);
    }

    [Fact]
    public void WithTheOptionOnOnlyAnAcceptedPreInvoiceIsInvoiced()
    {
        var generated = Generated();
        var changesRequested = Generated();
        changesRequested.RespondPreInvoice(ProjectPreInvoiceAnswer.ChangesRequested, "Otra fecha", ProjectPreInvoiceResponder.Member, Now);
        var voided = Generated();
        voided.VoidPreInvoice("Cambió la cuenta", InvoiceGates.Of(), Now);

        foreach (var charge in new[] { Marked(), generated, changesRequested, voided })
        {
            var version = charge.Version;

            Assert.False(charge.CanInvoice(InvoiceGates.Of(preInvoice: true)));
            Assert.Equal(
                "projects.charge.pre_invoice_not_accepted",
                CodeOf(() => charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: true), Later)));
            Assert.Equal((ProjectChargeStatus.Confirmed, version), (charge.Status, charge.Version));
            Assert.Null(charge.InvoiceNumber);
        }

        var accepted = Accepted();

        Assert.True(accepted.CanInvoice(InvoiceGates.Of(preInvoice: true)));
        Assert.NotEmpty(accepted.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: true), Later));
        Assert.Equal(ProjectChargeStatus.Invoiced, accepted.Status);
    }

    [Fact]
    public void WithTheOptionOffItIsInvoicedAsBefore()
    {
        foreach (var charge in new[] { Marked(), Generated() })
        {
            Assert.True(charge.CanInvoice(InvoiceGates.Of(preInvoice: false)));

            charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later);

            Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        }
    }

    [Fact]
    public void AnAlreadyInvoicedChargeIsCorrectedWithTheOptionOn()
    {
        var charge = Marked();
        charge.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);

        var changed = charge.SetInvoice("FV-1025", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: true), Later);

        Assert.NotEmpty(changed);
        Assert.Equal("FV-1025", charge.InvoiceNumber);
    }

    [Fact]
    public void TheStateErrorsComeFirst()
    {
        var voided = Marked();
        voided.Void("Se marcó por error", InvoiceGates.Of(), Now);
        var paid = Marked();
        paid.SetInvoice("FV-1024", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
        paid.SetPayment(new DateOnly(2026, 12, 21), null, new DateOnly(2026, 12, 22), Now);

        Assert.Equal(
            "projects.charge.not_confirmed",
            CodeOf(() => voided.SetInvoice("FV-1025", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: true), Later)));
        Assert.Equal("projects.charge.paid", CodeOf(() => paid.SetInvoice("FV-1025", IssuedOn, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: true), Later)));
    }
}
