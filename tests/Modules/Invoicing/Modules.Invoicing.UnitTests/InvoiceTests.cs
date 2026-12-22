using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-11-18 §5.4 y §5.6: los estados de una factura del proveedor y lo que cada transición deja.</summary>
public sealed class InvoiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    private static Invoice NewPending(InvoiceKind kind = InvoiceKind.Order) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceFixtures.Provider, Guid.CreateVersion7(), Guid.CreateVersion7(), kind, """{"a":1}""", 7, Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);

    private static string CodeOf(Action action) => Assert.Throws<InvoicingDomainException>(action).Code;

    private static Invoice NewOfAProjectCharge(Guid charge) =>
        Invoice.PendingForProjectCharge(
            Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceFixtures.Provider, Guid.CreateVersion7(), charge, """{"a":1}""", 7, Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);

    [Fact]
    public void AProjectChargeInvoiceHasTheChargeAsItsOnlySource()
    {
        var charge = Guid.CreateVersion7();

        var invoice = NewOfAProjectCharge(charge);

        Assert.Equal(charge, invoice.ProjectChargeId);
        Assert.Null(invoice.OrderId);
        Assert.Equal(InvoiceKind.ProjectCharge, invoice.Kind);
        Assert.Equal(InvoiceStatus.Pending, invoice.Status);
        Assert.Equal(7, invoice.OrderVersion);
        Assert.True(invoice.IsLive);
        Assert.True(invoice.IsOpen);
    }

    [Theory]
    [InlineData(InvoiceKind.Order)]
    [InlineData(InvoiceKind.Freight)]
    public void AnOrderInvoiceHasNoProjectCharge(InvoiceKind kind)
    {
        var order = Guid.CreateVersion7();

        var invoice = Invoice.PendingFor(
            Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceFixtures.Provider, Guid.CreateVersion7(), order, kind, """{"a":1}""", 7, Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);

        Assert.Equal(order, invoice.OrderId);
        Assert.Null(invoice.ProjectChargeId);
    }

    [Fact]
    public void AnInvoiceOfAnOrderCannotBeOfAProjectCharge() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => NewPending(InvoiceKind.ProjectCharge));

    [Fact]
    public void ANewInvoiceIsPendingWithItsKeyAndItsBytesAndIsBeingSent()
    {
        var invoice = NewPending();

        Assert.Equal(InvoiceStatus.Pending, invoice.Status);
        Assert.Equal(InvoiceIdempotencyKey.For(invoice.Id), invoice.IdempotencyKey);
        Assert.Equal("""{"a":1}""", invoice.RequestJson);
        Assert.Equal(7, invoice.OrderVersion);
        Assert.Equal(0, invoice.Attempts);
        Assert.True(invoice.IsLive);
        Assert.True(invoice.IsOpen);
        Assert.False(invoice.OrderChanged);
    }

    [Fact]
    public void BeginningToSendCountsTheAttemptAndClaimsTheRowUntilTheLeaseEnds()
    {
        var invoice = NewPending();

        invoice.BeginSend(Now);

        Assert.Equal(1, invoice.Attempts);
        Assert.True(invoice.IsBeingSent(Now.AddSeconds(30)));
        Assert.False(invoice.IsBeingSent(Now + InvoiceFixtures.Timings.SendLease + TimeSpan.FromSeconds(1)));

        invoice.MarkTransient(null, Now.AddSeconds(31));

        Assert.False(invoice.IsBeingSent(Now.AddSeconds(32)));
        Assert.Equal(InvoiceStatus.Pending, invoice.Status);
    }

    [Fact]
    public void ACreatedInvoiceKeepsItsNumberIdAndTotal()
    {
        var invoice = NewPending();

        invoice.MarkCreated("id-1", "FV-1-123", 288490.5m, null, Now);

        Assert.Equal(InvoiceStatus.Created, invoice.Status);
        Assert.Equal(("id-1", "FV-1-123", 288490.5m), (invoice.ProviderInvoiceId, invoice.Number, invoice.ProviderTotal));
        Assert.Null(invoice.Cufe);
        Assert.False(invoice.IsBeingSent(Now));
    }

    [Fact]
    public void ACreatedInvoiceWithACufeIsStamped()
    {
        var invoice = NewPending();

        invoice.MarkCreated("id-1", "FV-1-123", 100m, "cufe-abc", Now);

        Assert.Equal(InvoiceStatus.Stamped, invoice.Status);
        Assert.Equal("cufe-abc", invoice.Cufe);
    }

    [Fact]
    public void ARejectionKeepsTheCodeTheDetailAndTheExpectedTotalAndFreesTheOrder()
    {
        var invoice = NewPending();

        invoice.MarkRejected("invoicing.invoice.totals_mismatch", "invalid_total_payments: 288490.5", 288490.5m, Now);

        Assert.Equal(InvoiceStatus.Rejected, invoice.Status);
        Assert.Equal("invoicing.invoice.totals_mismatch", invoice.ErrorCode);
        Assert.Equal(288490.5m, invoice.ExpectedPaymentsTotal);
        Assert.False(invoice.IsLive);
        Assert.False(invoice.IsOpen);
    }

    [Fact]
    public void TheErrorDetailIsCut()
    {
        var invoice = NewPending();

        invoice.MarkRejected("x", new string('e', 5000), null, Now);

        Assert.Equal(Invoice.ErrorDetailMaxLength, invoice.ErrorDetail!.Length);
    }

    [Fact]
    public void APendingOlderThanADayBecomesUnknown()
    {
        var invoice = NewPending();

        Assert.False(invoice.ExpireIfStale(Now.AddHours(23).AddMinutes(59)));
        Assert.Equal(InvoiceStatus.Pending, invoice.Status);

        Assert.True(invoice.ExpireIfStale(Now.AddHours(24).AddSeconds(1)));
        Assert.Equal(InvoiceStatus.Unknown, invoice.Status);
        Assert.True(invoice.IsOpen);
        Assert.True(invoice.IsLive);
    }

    [Fact]
    public void OnlyAPendingExpires()
    {
        var invoice = NewPending();
        invoice.MarkCreated("id-1", "FV-1-123", 100m, null, Now);

        Assert.False(invoice.ExpireIfStale(Now.AddDays(5)));
        Assert.Equal(InvoiceStatus.Created, invoice.Status);
    }

    [Fact]
    public void OnlyAnUnknownOrAPendingNotBeingSentCanBeResolved()
    {
        var sending = NewPending();
        sending.BeginSend(Now);
        var created = NewPending();
        created.MarkCreated("id-1", "FV-1-123", 100m, null, Now);
        var rejected = NewPending();
        rejected.MarkRejected("x", "y", null, Now);

        foreach (var invoice in new[] { sending, created, rejected })
        {
            Assert.Equal("invoicing.invoice.state_invalid", CodeOf(() => invoice.ResolveExists("FV-1-999", Now)));
            Assert.Equal("invoicing.invoice.state_invalid", CodeOf(() => invoice.ResolveMissing(Now)));
        }

        var idle = NewPending();

        idle.ResolveMissing(Now);

        Assert.Equal(InvoiceStatus.Failed, idle.Status);
    }

    [Fact]
    public void AnUnknownResolvedAsExistsBecomesCreatedWithThatNumber()
    {
        var invoice = NewPending();
        invoice.ExpireIfStale(Now.AddDays(2));

        invoice.ResolveExists(" FV-1-999 ", Now.AddDays(2));

        Assert.Equal(InvoiceStatus.Created, invoice.Status);
        Assert.Equal("FV-1-999", invoice.Number);
        Assert.Null(invoice.ProviderInvoiceId);
    }

    [Fact]
    public void AnUnknownResolvedAsExistsNeedsANumber()
    {
        var invoice = NewPending();
        invoice.ExpireIfStale(Now.AddDays(2));

        Assert.Equal("invoicing.invoice.state_invalid", CodeOf(() => invoice.ResolveExists(" ", Now)));
        Assert.Equal(InvoiceStatus.Unknown, invoice.Status);
    }

    [Fact]
    public void AnUnknownResolvedAsMissingBecomesFailedAndFreesTheOrder()
    {
        var invoice = NewPending();
        invoice.ExpireIfStale(Now.AddDays(2));

        invoice.ResolveMissing(Now.AddDays(2));

        Assert.Equal(InvoiceStatus.Failed, invoice.Status);
        Assert.False(invoice.IsLive);
    }

    [Fact]
    public void AStampRetryMovesCreatedToStampedOrStampRejected()
    {
        var stamped = NewPending();
        stamped.MarkCreated("id-1", "FV-1-123", 100m, null, Now);
        var rejected = NewPending();
        rejected.MarkCreated("id-2", "FV-1-124", 100m, null, Now);

        stamped.MarkStamped("cufe-1", Now);
        rejected.MarkStampRejected("dian.rejected", "Regla 90", Now);

        Assert.Equal((InvoiceStatus.Stamped, "cufe-1"), (stamped.Status, stamped.Cufe));
        Assert.Equal((InvoiceStatus.StampRejected, "dian.rejected"), (rejected.Status, rejected.ErrorCode));
        // Una rechazada por la DIAN se vuelve a estampar desde el proveedor.
        rejected.MarkStamped("cufe-2", Now);
        Assert.Equal(InvoiceStatus.Stamped, rejected.Status);
        Assert.Null(rejected.ErrorCode);
    }

    [Fact]
    public void OnlyACreatedOrStampRejectedInvoiceWithAProviderIdCanBeStamped()
    {
        var pending = NewPending();
        var noId = NewPending();
        noId.ExpireIfStale(Now.AddDays(2));
        noId.ResolveExists("FV-1-5", Now);

        Assert.Equal("invoicing.invoice.state_invalid", CodeOf(() => pending.MarkStamped("c", Now)));
        Assert.Equal("invoicing.invoice.state_invalid", CodeOf(() => noId.MarkStamped("c", Now)));
        Assert.False(noId.CanStamp);
    }

    [Fact]
    public void AnInvoiceNeverSentCanBeFailed()
    {
        var invoice = NewPending(InvoiceKind.Freight);

        invoice.MarkFailed("invoicing.invoice.order_rejected", "The order invoice was rejected.", Now);

        Assert.Equal(InvoiceStatus.Failed, invoice.Status);
        Assert.False(invoice.IsLive);
    }

    [Fact]
    public void TheOrderChangedFlagIsKept()
    {
        var invoice = NewPending();

        invoice.MarkOrderChanged();

        Assert.True(invoice.OrderChanged);
    }

    // Spec 2026-11-25 §1: la factura que una persona anuló en el proveedor deja de ser vigente y conserva lo que la identifica allá.
    [Fact]
    public void ACreatedInvoiceIsAnnulledKeepingItsProviderData()
    {
        var invoice = NewPending();
        invoice.MarkCreated("id-1", "FV-1-1", 100m, null, Now);

        invoice.MarkAnnulled(false, Now.AddMinutes(1));

        Assert.Equal(InvoiceStatus.Annulled, invoice.Status);
        Assert.False(invoice.IsLive);
        Assert.False(invoice.IsOpen);
        Assert.Equal("invoicing.invoice.annulled_by_provider", invoice.ErrorCode);
        Assert.Equal(("id-1", "FV-1-1", 100m), (invoice.ProviderInvoiceId, invoice.Number, invoice.ProviderTotal));
        Assert.False(invoice.HasPdf);
        Assert.False(invoice.CanStamp);
        Assert.Equal(Now.AddMinutes(1), invoice.UpdatedAt);
    }

    [Fact]
    public void ADeletedInvoiceCarriesTheDeletedCode()
    {
        var invoice = NewPending();
        invoice.MarkCreated("id-1", "FV-1-1", 100m, null, Now);

        invoice.MarkAnnulled(true, Now.AddMinutes(1));

        Assert.Equal(InvoiceStatus.Annulled, invoice.Status);
        Assert.Equal("invoicing.invoice.deleted_by_provider", invoice.ErrorCode);
    }

    [Fact]
    public void AStampedInvoiceIsAnnulledKeepingItsCufe()
    {
        var invoice = NewPending();
        invoice.MarkCreated("id-1", "FV-1-1", 100m, "cufe-abc", Now);

        Assert.True(invoice.IsAnnulmentVerifiable);
        invoice.MarkAnnulled(false, Now.AddMinutes(1));

        Assert.Equal((InvoiceStatus.Annulled, "cufe-abc"), (invoice.Status, invoice.Cufe));
    }

    [Fact]
    public void AStampRejectedInvoiceIsAnnulledAndLosesTheDianError()
    {
        var invoice = NewPending();
        invoice.MarkCreated("id-1", "FV-1-1", 100m, null, Now);
        invoice.MarkStampRejected("x", "y", Now);

        Assert.True(invoice.IsAnnulmentVerifiable);
        invoice.MarkAnnulled(false, Now.AddMinutes(1));

        Assert.Equal(InvoiceStatus.Annulled, invoice.Status);
        Assert.Null(invoice.ErrorDetail);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("unknown")]
    [InlineData("rejected")]
    [InlineData("failed")]
    [InlineData("annulled")]
    [InlineData("resolved_without_id")]
    public void OnlyAVerifiableInvoiceCanBeAnnulled(string state)
    {
        var invoice = NewPending();
        switch (state)
        {
            case "unknown":
                invoice.ExpireIfStale(Now.AddDays(2));
                break;
            case "rejected":
                invoice.MarkRejected("x", "y", null, Now);
                break;
            case "failed":
                invoice.MarkFailed("x", "y", Now);
                break;
            case "annulled":
                invoice.MarkCreated("id-1", "FV-1-1", 100m, null, Now);
                invoice.MarkAnnulled(false, Now);
                break;
            case "resolved_without_id":
                invoice.ResolveExists("FV-1-5", Now);
                break;
        }

        var before = invoice.Status;

        Assert.False(invoice.IsAnnulmentVerifiable);
        Assert.Equal("invoicing.invoice.state_invalid", CodeOf(() => invoice.MarkAnnulled(false, Now.AddDays(2))));
        Assert.Equal(before, invoice.Status);
    }

    // Un motivo que sólo deja un envío que salió, guardado sin unanswered_at, cuenta como intento sin respuesta, lo haya escrito el
    // prefijo anterior o el actual.
    [Theory]
    [InlineData("siigo.invoice.timeout")]
    [InlineData("siigo.invoice.network")]
    [InlineData("siigo.invoice.rate_limited")]
    [InlineData("invoicing.invoice.provider_service")]
    public void AStoredReasonOfASentRequestAwaitsConfirmationWhateverItsPrefix(string storedCode)
    {
        var invoice = NewPending();
        invoice.BeginSend(Now);
        invoice.MarkTransient(storedCode, Now);

        Assert.True(invoice.IsAwaitingConfirmation(Now));
    }

    [Fact]
    public void ToStringNeverPrintsTheBody() =>
        Assert.DoesNotContain("\"a\"", NewPending().ToString(), StringComparison.Ordinal);
}
