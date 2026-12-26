using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>En qué está el enlace de un envío (spec 2026-12-23, tarjeta 662): la única regla de cuándo la página pública responde 404, 409 o
/// sólo lectura. La prefactura 7 nace con la cuenta <c>Bancolombia 100 COP</c> y se envía con el envío A.</summary>
public sealed class ProjectPreInvoiceLinkStateTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid Milestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly Guid SendA = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid SendB = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly ProjectBillingPayee Payee = new(Company, new ProjectBillingAccount("Bancolombia", "100", "COP"));

    private static ProjectCharge Sent()
    {
        var charge = ProjectCharge.Mark(
            Tenant, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Milestone, null, Now);
        charge.GeneratePreInvoice(7, Payee, preInvoiceRequired: true, Now);
        charge.SendPreInvoice(SendA, Now);
        return charge;
    }

    private static void Answer(ProjectCharge charge, ProjectPreInvoiceAnswer answer, ProjectPreInvoiceResponder responder) =>
        charge.RespondPreInvoice(answer, null, responder, Later);

    [Fact]
    public void TheLastSendIsOpen()
    {
        var charge = Sent();

        Assert.Equal(ProjectPreInvoiceLinkState.Open, charge.PreInvoiceLinkStateOf(SendA));
        Assert.Equal(ProjectPreInvoiceLinkState.Replaced, charge.PreInvoiceLinkStateOf(Guid.CreateVersion7()));
    }

    [Fact]
    public void AResendReplacesThePreviousLink()
    {
        var charge = Sent();

        var send = charge.SendPreInvoice(SendB, Later);

        Assert.Equal(ProjectPreInvoiceLinkState.Replaced, charge.PreInvoiceLinkStateOf(SendA));
        Assert.Equal(ProjectPreInvoiceLinkState.Open, charge.PreInvoiceLinkStateOf(SendB));

        charge.UndoPreInvoiceSend(send, Later);

        Assert.Equal(ProjectPreInvoiceLinkState.Open, charge.PreInvoiceLinkStateOf(SendA));
        Assert.Equal(ProjectPreInvoiceLinkState.Replaced, charge.PreInvoiceLinkStateOf(SendB));
    }

    [Theory]
    [InlineData(ProjectPreInvoiceAnswer.Accepted)]
    [InlineData(ProjectPreInvoiceAnswer.ChangesRequested)]
    public void TheAnswerOfTheCustomerStaysReadable(ProjectPreInvoiceAnswer answer)
    {
        var charge = Sent();

        Answer(charge, answer, ProjectPreInvoiceResponder.Client);

        Assert.Equal(ProjectPreInvoiceLinkState.Answered, charge.PreInvoiceLinkStateOf(SendA));
    }

    [Fact]
    public void TheAnswerStaysReadableAfterInvoicingAndPaying()
    {
        var charge = Sent();
        Answer(charge, ProjectPreInvoiceAnswer.Accepted, ProjectPreInvoiceResponder.Client);

        charge.SetInvoice("FV-1024", Today, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: true), Later);
        var invoiced = charge.PreInvoiceLinkStateOf(SendA);
        charge.SetPayment(Today, null, Today, Later);

        Assert.Equal(ProjectPreInvoiceLinkState.Answered, invoiced);
        Assert.Equal(ProjectPreInvoiceLinkState.Answered, charge.PreInvoiceLinkStateOf(SendA));
    }

    [Fact]
    public void WhatTheTeamClosedIsClosed()
    {
        var byMember = Sent();
        Answer(byMember, ProjectPreInvoiceAnswer.Accepted, ProjectPreInvoiceResponder.Member);
        var voided = Sent();
        voided.VoidPreInvoice("Se corrigió", InvoiceGates.Of(), Later);
        var chargeVoided = Sent();
        chargeVoided.Void("Se anuló", InvoiceGates.Of(), Later);
        var invoiced = Sent();
        invoiced.SetInvoice("FV-1024", Today, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Later);

        Assert.All(
            new[] { byMember, voided, chargeVoided, invoiced },
            charge => Assert.Equal(ProjectPreInvoiceLinkState.Closed, charge.PreInvoiceLinkStateOf(SendA)));
    }

    [Fact]
    public void AskingForChangesClosesWhenSomethingNewerReplacesIt()
    {
        var charge = Sent();
        Answer(charge, ProjectPreInvoiceAnswer.ChangesRequested, ProjectPreInvoiceResponder.Client);
        var voided = Sent();
        Answer(voided, ProjectPreInvoiceAnswer.ChangesRequested, ProjectPreInvoiceResponder.Client);
        Assert.Equal(ProjectPreInvoiceLinkState.Answered, charge.PreInvoiceLinkStateOf(SendA));

        charge.GeneratePreInvoice(8, Payee, preInvoiceRequired: true, Later);
        voided.Void("Se anuló", InvoiceGates.Of(), Later);

        Assert.Equal(ProjectPreInvoiceLinkState.Closed, charge.PreInvoiceLinkStateOf(SendA));
        Assert.Equal(ProjectPreInvoiceLinkState.Closed, voided.PreInvoiceLinkStateOf(SendA));
    }
}
