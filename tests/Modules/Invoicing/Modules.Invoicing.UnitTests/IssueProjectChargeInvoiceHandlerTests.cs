using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Harness = Modules.Invoicing.UnitTests.ProjectChargeInvoiceHarness;

namespace Modules.Invoicing.UnitTests;

/// <summary>Emitir la factura de un cobro de proyecto (tarjeta 677).</summary>
public sealed class IssueProjectChargeInvoiceHandlerTests
{
    private readonly Harness _harness = new();

    private Invoice Row => Assert.Single(_harness.Invoices.Rows);

    [Fact]
    public async Task TheSnapshotOfThePreviewIsTheOneThatIsSent()
    {
        var invoice = await _harness.IssueAsync();

        Assert.Equal(1, _harness.Charges.Reads);
        Assert.Equal(
            [InvoicePreparationMode.Preview, InvoicePreparationMode.Issue], _harness.Preparations.Select(request => request.Mode));
        Assert.Same(_harness.Preparations[0].Charge, _harness.Preparations[1].Charge);
        Assert.Equal((InvoiceKind.ProjectCharge, 3L, _harness.ChargeId), (Row.Kind, Row.OrderVersion, Row.ProjectChargeId!.Value));
        Assert.Equal(("ProjectCharge", "Created", "FV-1-123", false), (invoice.Kind, invoice.Status, invoice.Number, invoice.OrderMarkFailed));
        Assert.Equal([("FV-1-123", Row.CreatedAt)], _harness.Charges.Marks);
        Assert.Equal([_harness.ChargeId], _harness.UnitOfWork.LockedCharges);
    }

    // Otro «Emitir» confirmó su fila mientras éste esperaba el candado: se ve al concederse y no nace una segunda.
    [Fact]
    public async Task AnInvoiceThatAppearsWithTheLockIsNotCreatedAgain()
    {
        Invoice? other = null;
        _harness.UnitOfWork.OnChargeLock = () => other = _harness.Seed(row => row.BeginSend(Harness.Now));

        var invoice = await _harness.IssueAsync();

        Assert.Equal(other!.Id, invoice.Id);
        Assert.Single(_harness.Invoices.Rows);
        Assert.Empty(_harness.Provider.Sent);
    }

    [Fact]
    public async Task WithoutAnOrderInForceNothingIsPrepared()
    {
        _harness.Charges.Charge = _harness.Charge(["projects.charge.purchase_order_required"]);

        var error = await Assert.ThrowsAsync<ProjectChargeNotInvoiceableException>(() => _harness.IssueAsync());

        Assert.Equal("projects.charge.purchase_order_required", error.Code);
        Assert.Equal(["projects.charge.purchase_order_required"], error.Missing.Select(value => value.Code));
        Assert.True(error.ProblemExtensions.ContainsKey("details"));
        Assert.Empty(_harness.Preparations);
        Assert.Empty(_harness.Provider.Sent);
        Assert.Empty(_harness.Invoices.Rows);
    }

    [Fact]
    public async Task EverythingThatBlocksIsListed()
    {
        _harness.Charges.Charge = _harness.Charge(
            ["projects.charge.pre_invoice_not_accepted", "projects.charge.purchase_order_required"]);

        var error = await Assert.ThrowsAsync<ProjectChargeNotInvoiceableException>(() => _harness.IssueAsync());

        Assert.Equal("projects.charge.pre_invoice_not_accepted", error.Code);
        Assert.Equal(
            ["projects.charge.pre_invoice_not_accepted", "projects.charge.purchase_order_required"],
            error.Missing.Select(value => value.Code));
    }

    [Fact]
    public async Task ADifferenceOfOneCentStopsBeforeWritingInTheProvider()
    {
        _harness.Provider.ProjectPreparation = request =>
        {
            _harness.Preparations.Add(request);
            return Harness.Ready(1_759_999.99m);
        };

        var error = await Assert.ThrowsAsync<InvoiceTotalsMismatchException>(() => _harness.IssueAsync());

        Assert.Equal((Harness.Total, 1_787_866.66m), (error.QepTotal, error.ComputedTotal));
        Assert.Equal(InvoicePreparationMode.Preview, Assert.Single(_harness.Preparations).Mode);
        Assert.Empty(_harness.Invoices.Rows);
    }

    [Fact]
    public async Task ADifferenceThatAppearsWhenIssuingAlsoStops()
    {
        _harness.Provider.ProjectPreparation = request =>
            Harness.Ready(request.Mode == InvoicePreparationMode.Issue ? 1_759_999.99m : 1_760_000m);

        await Assert.ThrowsAsync<InvoiceTotalsMismatchException>(() => _harness.IssueAsync());

        Assert.Empty(_harness.Invoices.Rows);
        Assert.Empty(_harness.Provider.Sent);
    }

    [Theory]
    [InlineData("company", "invoicing.invoice.no_company")]
    [InlineData("assignment", "invoicing.invoice.no_connection")]
    [InlineData("unconfigured", "invoicing.invoice.no_connection")]
    [InlineData("currency", "invoicing.invoice.currency_unsupported")]
    [InlineData("connection", "invoicing.connection_unavailable")]
    [InlineData("customer", "invoicing.invoice.not_ready")]
    [InlineData("account", "invoicing.invoice.not_ready")]
    public async Task WhatIsMissingKeepsItsCode(string what, string code)
    {
        switch (what)
        {
            case "company":
                _harness.Charges.Charge = _harness.Charge(withCompany: false);
                break;
            case "assignment":
                _harness.Assignments.Rows.Clear();
                break;
            case "unconfigured":
                _harness.Provider.Refusal = _ => InvoicePreparationRefusal.NotConfigured;
                break;
            case "currency":
                _harness.Provider.Refusal = _ => InvoicePreparationRefusal.CurrencyUnsupported;
                break;
            case "connection":
                _harness.Provider.Usable = () => throw new InvoicingConnectionUnavailableException("paused");
                break;
            case "customer":
                _harness.Charges.Charge = _harness.Charge(missing: [new InvoiceMissing("customer_identification_missing", null, null)]);
                break;
            default:
                _harness.Provider.ProjectPreparation = _ =>
                    new InvoicePreparation.NotReady([new InvoiceMissing("variant_unlinked", "v1", "Horas")]);
                break;
        }

        var error = await Assert.ThrowsAnyAsync<Exception>(() => _harness.IssueAsync());

        // La conexión inutilizable es 409 (conflicto); lo demás, 422 (dominio).
        Assert.Equal(code, (error as BuildingBlocks.Domain.DomainException)?.Code ?? ((ResourceConflictException)error).Code);
        Assert.Empty(_harness.Invoices.Rows);
        Assert.Empty(_harness.Provider.Sent);
    }

    [Fact]
    public async Task AnUnansweredInvoiceWaitsForAPerson()
    {
        _harness.Provider.Send = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, true);

        var invoice = await _harness.IssueAsync();

        Assert.Equal(("Pending", true), (invoice.Status, invoice.AwaitingConfirmation));
        Assert.Single(_harness.Provider.Sent);
        Assert.Empty(_harness.Charges.Marks);
    }

    [Fact]
    public async Task RepeatingSendsTheSameBytesAndKey()
    {
        _harness.Provider.Send = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, true);
        await _harness.IssueAsync();

        await _harness.IssueAsync();

        Assert.Equal(2, _harness.Provider.Sent.Count);
        Assert.Equal(_harness.Provider.Sent[0].Payload, _harness.Provider.Sent[1].Payload);
        Assert.Equal(_harness.Provider.Sent[0].IdempotencyKey, _harness.Provider.Sent[1].IdempotencyKey);
        Assert.Equal(2, _harness.Preparations.Count);
    }

    // Reenviar manda el cuerpo ya guardado (tarjeta 753): un dato de la foto que no se puede leer no lo puede impedir.
    [Fact]
    public async Task ResendingDoesNotNeedTheSnapshotOfTheCharge()
    {
        _harness.Seed(value => value.BeginSend(Harness.Now.AddHours(-1)));
        _harness.Charges.GetFails = new InvalidOperationException("The snapshot cannot be read.");

        var invoice = await _harness.IssueAsync();

        Assert.Equal("Created", invoice.Status);
        Assert.Equal("""{"a":1}""", Assert.Single(_harness.Provider.Sent).Payload);
    }

    // La fila quedó sin mandarse y el cobro se anuló por un camino que no la vio: reenviarla crearía en el proveedor una factura de un cobro
    // anulado. Queda para que una persona la resuelva.
    [Fact]
    public async Task APendingInvoiceOfAChargeNoLongerConfirmedIsNotSentAgain()
    {
        var row = _harness.Seed(value => value.BeginSend(Harness.Now.AddHours(-1)));
        _harness.Charges.Charge = _harness.Charge() with { IsConfirmed = false };

        var invoice = await _harness.IssueAsync();

        Assert.Equal(row.Id, invoice.Id);
        Assert.Equal("Pending", invoice.Status);
        Assert.Empty(_harness.Provider.Sent);
        Assert.False(row.IsBeingSent(Harness.Now));
        Assert.True(row.IsAwaitingConfirmation(Harness.Now));
        Assert.Equal(1, _harness.UnitOfWork.Saves);
        Assert.Empty(_harness.Charges.Marks);
    }

    // El proveedor ya creó la factura: no poder leer el cobro después no puede perder esa respuesta.
    [Fact]
    public async Task AFailureReadingTheChargeAfterTheAnswerStillSavesTheInvoice()
    {
        _harness.Charges.VersionFails = new OperationCanceledException();

        var invoice = await _harness.IssueAsync();

        var row = Assert.Single(_harness.Invoices.Rows);
        Assert.Equal(InvoiceStatus.Created, row.Status);
        Assert.True(row.OrderChanged);
        Assert.Equal("Created", invoice.Status);
        Assert.Equal(2, _harness.UnitOfWork.Saves);
        Assert.Single(_harness.Charges.Marks);
    }

    [Fact]
    public async Task AnInvoiceBeingSentIsReturnedAsItIs()
    {
        _harness.Seed(row => row.BeginSend(Harness.Now));

        var invoice = await _harness.IssueAsync();

        Assert.Equal("Pending", invoice.Status);
        Assert.Empty(_harness.Provider.Sent);
        Assert.Equal(0, _harness.Charges.Reads);
    }

    [Fact]
    public async Task ACreatedInvoiceIsOnlyMarkedAgain()
    {
        _harness.Seed(Harness.Created);

        var invoice = await _harness.IssueAsync();

        Assert.Equal(("Created", false), (invoice.Status, invoice.OrderMarkFailed));
        Assert.Empty(_harness.Provider.Sent);
        Assert.Equal(0, _harness.Charges.Reads);
        Assert.Equal("FV-1-123", Assert.Single(_harness.Charges.Marks).Number);
    }

    [Fact]
    public async Task AMarkThatFailsDoesNotFailTheRequest()
    {
        _harness.Charges.MarkFails = new InvalidOperationException("boom");

        var invoice = await _harness.IssueAsync();

        Assert.Equal(("Created", true), (invoice.Status, invoice.OrderMarkFailed));
    }

    [Fact]
    public async Task ClosingTheTabDoesNotLoseTheAnswer()
    {
        using var caller = new CancellationTokenSource();
        _harness.Provider.Send = _ =>
        {
            caller.Cancel();
            return new InvoiceSendResult.Created("p-1", "FV-1-123", 1_594_266.67m, null);
        };

        await _harness.IssueAsync(caller.Token);

        Assert.Equal(InvoiceStatus.Created, Row.Status);
        Assert.Single(_harness.Charges.Marks);
    }

    [Fact]
    public async Task AChargeThatChangedMeanwhileIsFlagged()
    {
        _harness.Charges.Version = 4;

        var invoice = await _harness.IssueAsync();

        Assert.True(invoice.OrderChanged);
    }
}
