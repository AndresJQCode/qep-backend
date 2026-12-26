using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Harness = Modules.Invoicing.UnitTests.ProjectChargeInvoiceHarness;

namespace Modules.Invoicing.UnitTests;

/// <summary>Sellar, resolver, anular, leer y bajar la factura de un cobro de proyecto (tarjeta 677).</summary>
public sealed class ProjectChargeInvoiceActionsHandlerTests
{
    private readonly Harness _harness = new();

    private void Unanswered(TimeSpan ago) => _harness.Seed(
        row => row.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Harness.Now - ago));

    private Invoice Annullable(bool annulled = true)
    {
        var row = _harness.Seed(Harness.Created);
        _harness.Charges.MarkedNumber = "FV-1-123";
        _harness.Provider.Lookup = _ => new InvoiceLookupResult.Found(annulled, false, []);
        return row;
    }

    [Fact]
    public async Task StampingAcceptedKeepsTheCufe()
    {
        var row = _harness.Seed(Harness.Created);
        _harness.Provider.Stamp = _ => new InvoiceStampResult.Stamped("cufe-1");

        var invoice = await _harness.StampAsync();

        Assert.Equal(("Stamped", "cufe-1"), (invoice.Status, invoice.Cufe));
        Assert.Equal(InvoiceStatus.Stamped, row.Status);
        Assert.Equal([_harness.ChargeId], _harness.UnitOfWork.LockedCharges);
    }

    [Fact]
    public async Task StampingWithoutAnswerChangesNothing()
    {
        var row = _harness.Seed(Harness.Created);
        _harness.Provider.Stamp = _ => new InvoiceStampResult.NoAnswer(InvoiceNoAnswerReason.Timeout);

        var error = await Assert.ThrowsAsync<ServiceUnavailableException>(() => _harness.StampAsync());

        Assert.Equal("invoicing.provider_unavailable", error.Code);
        Assert.Equal(InvoiceStatus.Created, row.Status);
        Assert.Equal(0, _harness.UnitOfWork.Saves);
    }

    [Fact]
    public async Task ItExistsMarksTheCharge()
    {
        Unanswered(TimeSpan.Zero);

        var invoice = await _harness.ResolveAsync("exists", "FV-1-500");

        Assert.Equal(("Created", "FV-1-500", false), (invoice.Status, invoice.Number, invoice.OrderMarkFailed));
        Assert.Equal("FV-1-500", Assert.Single(_harness.Charges.Marks).Number);
    }

    [Fact]
    public async Task ItDoesNotExistLeavesItBillable()
    {
        Unanswered(TimeSpan.FromHours(1));

        var invoice = await _harness.ResolveAsync("missing");

        Assert.Equal("Failed", invoice.Status);
        Assert.Empty(_harness.Charges.Marks);
        Assert.Equal(InvoicingAuditActions.InvoiceResolved, Assert.Single(_harness.Audit.Details).Action);
    }

    [Fact]
    public async Task TooEarlyIsRejected()
    {
        Unanswered(TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<InvoiceResolveTooEarlyException>(() => _harness.ResolveAsync("missing"));

        Assert.Equal("invoicing.invoice.resolve_too_early", error.Code);
    }

    [Fact]
    public async Task ANumberOver40IsAFieldError()
    {
        Unanswered(TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => _harness.ResolveAsync("exists", new string('9', 41)));

        Assert.Equal("Number", Assert.Single(error.Errors).PropertyName);
        Assert.Empty(_harness.Charges.Marks);
    }

    [Fact]
    public async Task AConfirmedAnnulmentReleasesTheCharge()
    {
        var row = Annullable();

        var invoice = await _harness.AnnulAsync();

        Assert.Equal(("Annulled", false), (invoice.Status, invoice.OrderUnmarkFailed));
        Assert.Equal(InvoiceStatus.Annulled, row.Status);
        Assert.Equal(["FV-1-123"], _harness.Charges.Releases);
    }

    [Fact]
    public async Task NotAnnulledChangesNothing()
    {
        var row = Annullable(annulled: false);

        var error = await Assert.ThrowsAsync<InvoiceAnnulmentRejectedException>(() => _harness.AnnulAsync());

        Assert.Equal("invoicing.invoice.not_annulled", error.Code);
        Assert.Equal(InvoiceStatus.Created, row.Status);
        Assert.Empty(_harness.Charges.Releases);
    }

    [Fact]
    public async Task APaidChargeIsRejectedBeforeAskingTheProvider()
    {
        var row = Annullable();
        _harness.Charges.NotReleasable = new ResourceConflictException("projects.charge.paid", "Paid.");

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => _harness.AnnulAsync());

        Assert.Equal("projects.charge.paid", error.Code);
        Assert.Empty(_harness.Provider.Calls);
        Assert.Equal(InvoiceStatus.Created, row.Status);
    }

    [Fact]
    public async Task AReleaseThatFailsIsRetriedAlone()
    {
        Annullable();
        _harness.Charges.ReleaseFails = new InvalidOperationException("boom");

        var failed = await _harness.AnnulAsync();
        _harness.Charges.ReleaseFails = null;
        var retried = await _harness.AnnulAsync();

        Assert.Equal((true, true), (failed.OrderUnmarkFailed, failed.CanConfirmAnnulment));
        Assert.False(retried.OrderUnmarkFailed);
        Assert.Single(_harness.Provider.Calls);
        Assert.Equal(["FV-1-123"], _harness.Charges.Releases);
    }

    [Fact]
    public async Task ThePdfIsTheOneOfTheCurrentInvoice()
    {
        _harness.Seed(row => row.RecordRejection(InvoicingErrorCodes.InvoiceRejected, "x", null, false, Harness.Now));
        _harness.Seed(Harness.Created);
        _harness.Provider.Pdf = _ => new InvoicePdf(new byte[] { 1, 2 });

        var pdf = await _harness.PdfAsync();

        Assert.Equal("FV-1-123.pdf", pdf.FileName);
        Assert.Equal([1, 2], pdf.Content);
    }

    [Fact]
    public async Task ARejectedInvoiceIsStillShown()
    {
        _harness.Seed(row => row.RecordRejection(InvoicingErrorCodes.InvoiceRejected, "x", null, false, Harness.Now));

        var state = await _harness.GetAsync();

        Assert.Equal("Rejected", state.Invoice!.Status);
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => _harness.PdfAsync());
        Assert.Equal("invoicing.invoice.not_found", error.Code);
        Assert.Empty(_harness.Provider.Calls);
    }

    [Fact]
    public async Task WithoutInvoiceItIsNull()
    {
        Assert.Null((await _harness.GetAsync()).Invoice);
    }

    // Spec §2.9: sellar, resolver, anular y bajar el PDF empiezan como emitir, que termina exigiendo la membresía.
    [Theory]
    [InlineData("issue")]
    [InlineData("stamp")]
    [InlineData("resolve")]
    [InlineData("annulment")]
    [InlineData("pdf")]
    public async Task WithoutAnActiveMembershipEveryActionIsRefused(string action)
    {
        var harness = new Harness(isMember: false);
        harness.Seed(Harness.Created);
        Task Run() => action switch
        {
            "issue" => harness.IssueAsync(),
            "stamp" => harness.StampAsync(),
            "resolve" => harness.ResolveAsync("missing"),
            "annulment" => harness.AnnulAsync(),
            _ => harness.PdfAsync(),
        };

        await Assert.ThrowsAsync<RequestForbiddenException>(Run);
        Assert.Equal(0, harness.UnitOfWork.Transactions);
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("stamp")]
    [InlineData("resolve")]
    [InlineData("annulment")]
    [InlineData("pdf")]
    [InlineData("get")]
    public async Task EveryActionAsksForBothPermissions(string action)
    {
        Task Run(Harness harness) => action switch
        {
            "issue" => harness.IssueAsync(),
            "stamp" => harness.StampAsync(),
            "resolve" => harness.ResolveAsync("missing"),
            "annulment" => harness.AnnulAsync(),
            "pdf" => harness.PdfAsync(),
            _ => harness.GetAsync(),
        };
        var withoutBilling = new Harness();
        withoutBilling.Charges.Denied = new RequestForbiddenException("authorization.denied", "Denied.");
        var otherTenant = new Harness(contextTenant: Guid.CreateVersion7());
        var withoutInvoicing = new Harness(canIssue: false);

        await Assert.ThrowsAsync<RequestForbiddenException>(() => Run(withoutBilling));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Run(otherTenant));
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Run(withoutInvoicing));
        Assert.Equal(0, withoutInvoicing.UnitOfWork.Transactions);
        Assert.Equal(0, withoutInvoicing.Charges.Reads);
        Assert.Equal(0, withoutBilling.UnitOfWork.Transactions);
        Assert.Equal(0, otherTenant.UnitOfWork.Transactions);
    }
}
