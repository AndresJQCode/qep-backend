using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El envío de la prefactura dentro del cobro (spec 2026-12-23, tarjeta 659). La prefactura 7 nace <c>Generated</c> con la cuenta
/// <c>Bancolombia 100 COP</c> y el cobro queda en versión 2.</summary>
public sealed class ProjectPreInvoiceSendingTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid Milestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly Guid SendA = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid SendB = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
    private static readonly ProjectBillingPayee Payee = new(Company, new ProjectBillingAccount("Bancolombia", "100", "COP"));

    private static ProjectCharge Generated(ProjectBillingPayee? payee = null)
    {
        var charge = ProjectCharge.Mark(
            Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Milestone, null, Now);
        charge.GeneratePreInvoice(7, payee ?? Payee, preInvoiceRequired: true, Now);
        return charge;
    }

    private static string CodeOf(Action action) => Assert.Throws<ProjectsDomainException>(action).Code;

    private static ProjectPreInvoice PreInvoice(ProjectCharge charge) => charge.LatestPreInvoice!;

    [Fact]
    public void SendingMarksItAsSent()
    {
        var charge = Generated();

        charge.SendPreInvoice(SendA, Later);

        Assert.Equal(ProjectPreInvoiceStatus.Sent, PreInvoice(charge).Status);
        Assert.Equal(Later, PreInvoice(charge).SentAt);
        Assert.Equal(3, charge.Version);
        Assert.True(charge.IsPreInvoiceLinkOpen(SendA));
    }

    [Fact]
    public void WithoutAnAccountItIsNotSent()
    {
        var charge = Generated(new ProjectBillingPayee(Company, null));

        Assert.False(charge.CanSendPreInvoice);
        Assert.Equal("projects.pre_invoice.billing_account_required", CodeOf(() => charge.SendPreInvoice(SendA, Later)));
        Assert.Equal(ProjectPreInvoiceStatus.Generated, PreInvoice(charge).Status);
        Assert.Null(PreInvoice(charge).SentAt);
        Assert.Null(PreInvoice(charge).SendId);
        Assert.Equal(2, charge.Version);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("accepted")]
    [InlineData("changes")]
    [InlineData("voided")]
    [InlineData("invoiced")]
    public void OnlyAnOpenOneIsSent(string state)
    {
        var charge = state == "none"
            ? ProjectCharge.Mark(
                Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
                new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Milestone, null, Now)
            : Generated();
        switch (state)
        {
            case "accepted":
                charge.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
                break;
            case "changes":
                charge.RespondPreInvoice(ProjectPreInvoiceAnswer.ChangesRequested, null, ProjectPreInvoiceResponder.Member, Now);
                break;
            case "voided":
                charge.VoidPreInvoice("Cambió la cuenta", InvoiceGates.Of(), Now);
                break;
            case "invoiced":
                charge.SetInvoice("FV-1", new DateOnly(2026, 12, 20), Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
                break;
        }

        var version = charge.Version;

        Assert.False(charge.CanSendPreInvoice);
        Assert.Equal("projects.pre_invoice.closed", CodeOf(() => charge.SendPreInvoice(SendA, Later)));
        Assert.Equal(version, charge.Version);
    }

    [Fact]
    public void ResendingClosesThePreviousLink()
    {
        var charge = Generated();
        charge.SendPreInvoice(SendA, Now);

        charge.SendPreInvoice(SendB, Later);

        Assert.False(charge.IsPreInvoiceLinkOpen(SendA));
        Assert.True(charge.IsPreInvoiceLinkOpen(SendB));
        Assert.Equal(Later, PreInvoice(charge).SentAt);
    }

    [Fact]
    public void AFailedFirstSendGoesBackToGenerated()
    {
        var charge = Generated();
        var send = charge.SendPreInvoice(SendA, Now);

        Assert.True(charge.UndoPreInvoiceSend(send, Later));

        Assert.Equal(ProjectPreInvoiceStatus.Generated, PreInvoice(charge).Status);
        Assert.Null(PreInvoice(charge).SentAt);
        Assert.False(charge.IsPreInvoiceLinkOpen(SendA));
        Assert.False(charge.IsPreInvoiceBeingSent(Later));
        Assert.Equal(4, charge.Version);
    }

    [Fact]
    public void AFailedResendKeepsThePreviousOne()
    {
        var charge = Generated();
        charge.SendPreInvoice(SendA, Now);
        charge.FinishPreInvoiceSend(SendA, Now);
        var send = charge.SendPreInvoice(SendB, Later);

        charge.UndoPreInvoiceSend(send, Later);

        Assert.Equal(ProjectPreInvoiceStatus.Sent, PreInvoice(charge).Status);
        Assert.Equal(Now, PreInvoice(charge).SentAt);
        Assert.True(charge.IsPreInvoiceLinkOpen(SendA));
        Assert.False(charge.IsPreInvoiceLinkOpen(SendB));
    }

    [Fact]
    public void UndoingRespectsWhatHappenedMeanwhile()
    {
        var voided = Generated();
        var voidedSend = voided.SendPreInvoice(SendA, Now);
        voided.VoidPreInvoice("Cambió la cuenta", InvoiceGates.Of(), Now);
        Assert.True(voided.UndoPreInvoiceSend(voidedSend, Later));
        Assert.Equal(ProjectPreInvoiceStatus.Voided, PreInvoice(voided).Status);
        Assert.Null(PreInvoice(voided).SentAt);

        var byMember = Generated();
        var memberSend = byMember.SendPreInvoice(SendA, Now);
        byMember.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now);
        Assert.True(byMember.UndoPreInvoiceSend(memberSend, Later));
        Assert.Equal(ProjectPreInvoiceStatus.Accepted, PreInvoice(byMember).Status);
        Assert.Null(PreInvoice(byMember).SentAt);

        var byClient = Generated();
        var clientSend = byClient.SendPreInvoice(SendA, Now);
        byClient.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Client, Now);
        Assert.True(byClient.UndoPreInvoiceSend(clientSend, Later));
        Assert.Equal(ProjectPreInvoiceStatus.Accepted, PreInvoice(byClient).Status);
        Assert.Equal(Now, PreInvoice(byClient).SentAt);
        Assert.Equal(SendA, PreInvoice(byClient).SendId);
        Assert.False(byClient.IsPreInvoiceBeingSent(Now));

        var stale = Generated();
        var first = stale.SendPreInvoice(SendA, Now);
        stale.SendPreInvoice(SendB, Later);
        var version = stale.Version;
        Assert.False(stale.UndoPreInvoiceSend(first, Later));
        Assert.False(stale.FinishPreInvoiceSend(SendA, Later));
        Assert.Equal(version, stale.Version);
    }

    [Fact]
    public void TheClaimLastsTwoMinutesOrUntilItFinishes()
    {
        var charge = Generated();
        charge.SendPreInvoice(SendA, Now);

        Assert.True(charge.IsPreInvoiceBeingSent(Now.AddSeconds(119)));
        Assert.False(charge.IsPreInvoiceBeingSent(Now.AddMinutes(2)));

        Assert.True(charge.FinishPreInvoiceSend(SendA, Now.AddSeconds(5)));

        Assert.False(charge.IsPreInvoiceBeingSent(Now.AddSeconds(6)));
        Assert.Equal(ProjectPreInvoiceStatus.Sent, PreInvoice(charge).Status);
        Assert.Equal(4, charge.Version);
    }

    [Fact]
    public void ASentOneIsAnsweredAndVoidedLikeBefore()
    {
        var answered = Generated();
        answered.SendPreInvoice(SendA, Now);
        answered.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Later);
        Assert.Equal(ProjectPreInvoiceStatus.Accepted, PreInvoice(answered).Status);
        Assert.False(answered.IsPreInvoiceLinkOpen(SendA));

        var voided = Generated();
        voided.SendPreInvoice(SendA, Now);
        voided.VoidPreInvoice("Cambió la cuenta", InvoiceGates.Of(), Later);
        Assert.Equal(ProjectPreInvoiceStatus.Voided, PreInvoice(voided).Status);
        Assert.False(voided.IsPreInvoiceLinkOpen(SendA));

        var chargeVoided = Generated();
        chargeVoided.SendPreInvoice(SendA, Now);
        chargeVoided.Void("Cambió el alcance", InvoiceGates.Of(), Later);
        Assert.Equal(ProjectPreInvoiceStatus.Voided, PreInvoice(chargeVoided).Status);
        Assert.False(chargeVoided.IsPreInvoiceLinkOpen(SendA));
    }
}
