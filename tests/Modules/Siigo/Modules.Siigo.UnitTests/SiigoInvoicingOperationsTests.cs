using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Settings;
using Modules.Siigo.Domain;
using static Modules.Siigo.UnitTests.InvoiceTestData;

namespace Modules.Siigo.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2 y §6 (tarea 1.3): lo que Siigo hace por Facturación electrónica cuando es un proveedor. El borde es <c>ISiigoApi</c>:
/// se simula; el armador, la clasificación de errores y el ajuste de redondeo son los de verdad.
/// </summary>
public sealed class SiigoInvoicingOperationsTests
{
    private static readonly Guid TenantId = Guid.Parse("0193a1b2-000a-7000-8000-00000000000a");
    private static readonly Guid ConnectionId = Guid.Parse("0193a1b2-0009-7000-8000-000000000009");

    [Fact]
    public async Task PrepareIssueBuildsThePayloadAndCreatesTheCustomerOnce()
    {
        var harness = new Harness();

        var result = await harness.Prepare(SiigoPreparationMode.Issue);

        var ready = Assert.IsType<SiigoPreparation.Ready>(result);
        // La versión del pedido con la que se armó el borrador, para que la fila guarde esa y no otra lectura.
        Assert.Equal(7, ready.OrderVersion);
        var draft = Assert.Single(ready.Drafts);
        Assert.Equal((SiigoInvoiceKind.Order, 209000m), (draft.Kind, draft.Total));
        using var json = JsonDocument.Parse(draft.Request.Json);
        Assert.Equal(2, json.RootElement.GetProperty("items").GetArrayLength());
        Assert.Equal(209000m, json.RootElement.GetProperty("payments").EnumerateArray().Sum(payment => payment.GetProperty("value").GetDecimal()));
        Assert.Equal(1, harness.Api.CustomerSearches);
        Assert.Equal(1, harness.Api.CustomersCreated);
    }

    [Fact]
    public async Task PrepareIssueDoesNotCreateAnExistingCustomer()
    {
        var harness = new Harness { Api = { ExistingCustomer = new SiigoCustomerRef("c-1", "900123456") } };

        var result = await harness.Prepare(SiigoPreparationMode.Issue);

        Assert.IsType<SiigoPreparation.Ready>(result);
        Assert.Equal(1, harness.Api.CustomerSearches);
        Assert.Equal(0, harness.Api.CustomersCreated);
    }

    [Fact]
    public async Task PrepareIssueAnnotatesAnUnlinkedForeignCity()
    {
        var harness = new Harness { Input = OrderWithAnUnlinkedForeignCity() };

        await harness.Prepare(SiigoPreparationMode.Issue);

        Assert.Equal(1, harness.Inbox.Reports);
    }

    [Fact]
    public async Task PreparePreviewNotesTheForeignCityAndNeverWritesInSiigo()
    {
        var harness = new Harness { Input = OrderWithAnUnlinkedForeignCity() };

        await harness.Prepare(SiigoPreparationMode.Preview);

        Assert.Equal(1, harness.Inbox.Reports);
        Assert.Equal((0, 0), (harness.Api.CustomerSearches, harness.Api.CustomersCreated));
    }

    // Spec 2026-12-23 (tarjeta 676, CA-6): consultar la factura de un cobro no llama a Siigo ni anota la ciudad del exterior.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparingAProjectChargeCallsNobodyAndWritesNothing(bool unlinkedForeignCity)
    {
        // Sin códigos de ciudad: así el armado la reporta como sin vincular.
        var abroad = OrderWithAnUnlinkedForeignCity();
        abroad = abroad with { BilledParty = abroad.BilledParty with { CityCode = null, StateCode = null } };
        var harness = new Harness { Input = unlinkedForeignCity ? abroad : Order() };

        var result = await harness.Operations.PrepareProjectChargeAsync(
            TenantId, ConnectionId, harness.Input, SiigoPreparationMode.ReadOnly, CancellationToken.None);

        if (unlinkedForeignCity)
        {
            var missing = Assert.IsType<SiigoPreparation.NotReady>(result).Missing;
            Assert.Contains(missing, value => value.Code == "customer_city_unlinked");
        }
        else
        {
            Assert.Single(Assert.IsType<SiigoPreparation.Ready>(result).Drafts);
        }

        Assert.Equal((0, 0, 0), (harness.Api.CustomerSearches, harness.Api.CustomersCreated, harness.Inbox.Reports));
    }

    // Tarjeta 677: emitir la factura de un cobro crea el cliente como la de un pedido, pero la bandeja de ciudades del exterior sólo conoce
    // pedidos.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IssuingAProjectChargeCreatesTheCustomerAndLeavesTheInboxAlone(bool unlinkedForeignCity)
    {
        var harness = new Harness { Input = unlinkedForeignCity ? OrderWithAnUnlinkedForeignCity() : Order() };

        var result = await harness.Operations.PrepareProjectChargeAsync(
            TenantId, ConnectionId, harness.Input, SiigoPreparationMode.IssueProjectCharge, CancellationToken.None);

        Assert.IsType<SiigoPreparation.Ready>(result);
        Assert.Equal((1, 1, 0), (harness.Api.CustomerSearches, harness.Api.CustomersCreated, harness.Inbox.Reports));
    }

    // Tarjeta 677, CA-6: el correo al cliente sale según el ajuste de Siigo, igual que en la factura de un pedido.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheMailOfAChargeFollowsTheSetting(bool sendMail)
    {
        var harness = new Harness { Settings = Settings(sendMail: sendMail) };

        var ready = Assert.IsType<SiigoPreparation.Ready>(await harness.Operations.PrepareProjectChargeAsync(
            TenantId, ConnectionId, harness.Input, SiigoPreparationMode.IssueProjectCharge, CancellationToken.None));

        using var json = JsonDocument.Parse(Assert.Single(ready.Drafts).Request.Json);
        Assert.Equal(sendMail, json.RootElement.GetProperty("mail").GetProperty("send").GetBoolean());
    }

    [Fact]
    public async Task PrepareReturnsThePaymentsOfEachDraft()
    {
        var harness = new Harness { Input = Order() with { PaymentProofs = [new SiigoPaymentProofInput(ProofA, 100000m)] } };

        var ready = Assert.IsType<SiigoPreparation.Ready>(await harness.Prepare(SiigoPreparationMode.Preview));

        // El soporte y el saldo, a la forma de pago de la cuenta de cobro, con vencimiento el día de la factura.
        Assert.Equal(
            [
                new SiigoDraftPayment(ProofA, "9001", 100000m, Today),
                new SiigoDraftPayment(null, "9001", 109000m, Today),
            ],
            Assert.Single(ready.Drafts).Payments);
    }

    private static SiigoInvoiceInput OrderWithAnUnlinkedForeignCity() =>
        Order() with { BilledParty = Company() with { UnlinkedCity = new SiigoUnlinkedCity("US", "Miamy", Reportable: true) } };

    [Fact]
    public async Task PrepareReportsEverythingThatIsMissingTogether()
    {
        var harness = new Harness { Settings = Settings(linkVariants: false, linkAdvisor: false) };

        var result = await harness.Prepare(SiigoPreparationMode.Issue);

        var missing = Assert.IsType<SiigoPreparation.NotReady>(result).Missing;
        Assert.Contains(missing, value => value.Code == "seller_unlinked");
        Assert.Contains(missing, value => value.Code == "variant_unlinked" && value.Reference == Line1Variant.ToString() && value.Label == "Producto uno");
        // Con faltantes no se toca el cliente: crear uno no se deshace.
        Assert.Equal((0, 0), (harness.Api.CustomerSearches, harness.Api.CustomersCreated));
    }

    [Fact]
    public async Task PrepareReportsItemsThatDoNotAddUpToTheOrderTotal()
    {
        var harness = new Harness { Input = Order() with { ProductsTotal = 209002m, Total = 209002m, NetTotal = 209002m } };

        var result = await harness.Prepare(SiigoPreparationMode.Issue);

        var mismatch = Assert.IsType<SiigoPreparation.TotalsMismatch>(result);
        Assert.Equal((209002m, 209000m), (mismatch.QepTotal, mismatch.ComputedTotal));
    }

    [Fact]
    public async Task PrepareRefusesAnOrderThatIsNotInPesos()
    {
        var harness = new Harness { Input = Order() with { Currency = "USD" } };

        var result = await harness.Prepare(SiigoPreparationMode.Issue);

        Assert.Equal(SiigoPreparationRefusal.CurrencyUnsupported, Assert.IsType<SiigoPreparation.Refused>(result).Reason);
    }

    [Fact]
    public async Task PrepareRefusesAConnectionWithoutSettings()
    {
        var harness = new Harness { Settings = null };

        var result = await harness.Prepare(SiigoPreparationMode.Issue);

        Assert.Equal(SiigoPreparationRefusal.NotConfigured, Assert.IsType<SiigoPreparation.Refused>(result).Reason);
    }

    // Tarjeta 520 (CA-1): la disponibilidad pregunta lo mismo que la preparación, sin armar ni escribir. La moneda va antes que la
    // configuración, como al preparar.
    [Theory]
    [InlineData("USD", true, SiigoPreparationRefusal.CurrencyUnsupported)]
    [InlineData("USD", false, SiigoPreparationRefusal.CurrencyUnsupported)]
    [InlineData("COP", false, SiigoPreparationRefusal.NotConfigured)]
    [InlineData("COP", true, null)]
    public async Task RefusalForChecksTheCurrencyBeforeTheSettings(string currency, bool configured, SiigoPreparationRefusal? expected)
    {
        var harness = new Harness { Input = Order() with { Currency = currency } };
        if (!configured)
        {
            harness.Settings = null;
        }

        var refusal = await harness.Operations.RefusalForAsync(TenantId, ConnectionId, currency, CancellationToken.None);

        Assert.Equal(expected, refusal);
        // Sólo lee: a Siigo no se le pregunta nada.
        Assert.Equal((0, 0), (harness.Api.CustomerSearches, harness.Api.CustomersCreated));
        Assert.Equal(0, harness.Api.Calls);
    }

    [Fact]
    public async Task PrepareWithTheOrderAtHandGivesTheSameDraftAsByItsId()
    {
        var harness = new Harness();

        var byId = Assert.IsType<SiigoPreparation.Ready>(await harness.Prepare(SiigoPreparationMode.Preview));
        var withTheOrder = Assert.IsType<SiigoPreparation.Ready>(await harness.Operations.PrepareAsync(
            TenantId, ConnectionId, harness.Input, [], SiigoPreparationMode.Preview, CancellationToken.None));

        var (first, second) = (Assert.Single(byId.Drafts), Assert.Single(withTheOrder.Drafts));
        Assert.Equal((first.Request.Json, first.Total, byId.OrderVersion), (second.Request.Json, second.Total, withTheOrder.OrderVersion));
    }

    // Spec 2026-12-15 (cambiar de proveedor): pausar es dejar de emitir, no perder lo ya emitido.
    [Fact]
    public async Task APausedConnectionStillGivesThePdfTheStampAndTheLookupOfAnIssuedInvoice()
    {
        var harness = new Harness { Connections = new PausedConnections() };
        harness.Api.Pdf = [0x25, 0x50, 0x44, 0x46];
        harness.Api.StampOutcome = new SiigoStampOutcome.Stamped("cufe-9");
        harness.Api.Lookup = new SiigoInvoiceLookup.Found(false, "Draft");

        var pdf = await harness.Operations.GetPdfAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);
        var stamped = await harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);
        var found = await harness.Operations.LookupAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);

        Assert.Equal(new byte[] { 0x25, 0x50, 0x44, 0x46 }, pdf);
        Assert.Equal("cufe-9", Assert.IsType<SiigoStampResult.Stamped>(stamped).Cufe);
        Assert.IsType<SiigoLookupResult.Found>(found);
        Assert.Equal(3, harness.Api.Calls);
    }

    [Fact]
    public async Task APausedConnectionNeitherPreparesNorSendsNorResends()
    {
        var harness = new Harness { Connections = new PausedConnections() };

        var preparing = await Assert.ThrowsAsync<ResourceConflictException>(() => harness.Prepare(SiigoPreparationMode.Issue));
        var sending = await Assert.ThrowsAsync<ResourceConflictException>(
            () => harness.Operations.SendAsync(TenantId, ConnectionId, """{"a":1}""", "key", CancellationToken.None));
        var resending = await Assert.ThrowsAsync<ResourceConflictException>(
            () => harness.Operations.EnsureConnectionUsableAsync(TenantId, ConnectionId, CancellationToken.None));

        Assert.Equal(
            ("siigo.connection_unavailable", "siigo.connection_unavailable", "siigo.connection_unavailable"),
            (preparing.Code, sending.Code, resending.Code));
        Assert.Equal((0, 0), (harness.Api.CustomerSearches, harness.Api.CustomersCreated));
        Assert.Empty(harness.Api.SentKeys);
    }

    [Fact]
    public async Task RejectedCredentialsGiveNothingOfAnIssuedInvoice()
    {
        var harness = new Harness { Connections = new NeedsAttentionConnections() };

        var pdf = await Assert.ThrowsAsync<ResourceConflictException>(
            () => harness.Operations.GetPdfAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));
        var stamp = await Assert.ThrowsAsync<ResourceConflictException>(
            () => harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));
        var lookup = await Assert.ThrowsAsync<ResourceConflictException>(
            () => harness.Operations.LookupAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));

        Assert.Equal(
            ("siigo.connection_unavailable", "siigo.connection_unavailable", "siigo.connection_unavailable"),
            (pdf.Code, stamp.Code, lookup.Code));
        Assert.Equal(0, harness.Api.Calls);
    }

    [Fact]
    public async Task SendingGoesOutWithTheSameBytesAndTheSameKey()
    {
        var harness = new Harness();
        harness.Api.InvoiceOutcome = new SiigoInvoiceOutcome.Created("siigo-1", "FV-1-123", 209000m, "cufe-1");

        var result = await harness.Operations.SendAsync(TenantId, ConnectionId, """{"a":1}""", "key-1", CancellationToken.None);

        var created = Assert.IsType<SiigoSendResult.Created>(result);
        Assert.Equal(("siigo-1", "FV-1-123", 209000m, "cufe-1"), (created.Id, created.Number, created.Total, created.Cufe));
        Assert.Equal([("""{"a":1}""", "key-1")], harness.Api.SentKeys);
    }

    [Fact]
    public async Task ACreatedInvoiceWithoutCufeHasNotLeftForTheTaxAuthority()
    {
        var harness = new Harness();
        harness.Api.InvoiceOutcome = new SiigoInvoiceOutcome.Created("siigo-1", "FV-1-123", 100m, null);

        var created = Assert.IsType<SiigoSendResult.Created>(
            await harness.Operations.SendAsync(TenantId, ConnectionId, """{"a":1}""", "key-1", CancellationToken.None));

        Assert.Null(created.Cufe);
    }

    [Theory]
    [InlineData("invalid_reference", SiigoRejectionKind.Data, "invalid_reference")]
    [InlineData("documents_service", SiigoRejectionKind.ProviderOutage, "documents_service")]
    [InlineData("credentials_rejected", SiigoRejectionKind.CredentialsRejected, "credentials_rejected")]
    public async Task SendingMapsTheRejectionsToTheirKindWithOnlyTheCodes(string code, SiigoRejectionKind kind, string detail)
    {
        var harness = new Harness();
        harness.Api.InvoiceOutcome = new SiigoInvoiceOutcome.Rejected([new SiigoError(code, "The customer 900123456 is wrong")], null);

        var rejected = Assert.IsType<SiigoSendResult.Rejected>(
            await harness.Operations.SendAsync(TenantId, ConnectionId, """{"a":1}""", "key-1", CancellationToken.None));

        Assert.Equal((kind, detail, (string?)null), (rejected.Kind, rejected.Detail, rejected.AdjustedPayload));
    }

    [Fact]
    public async Task ARoundingDifferenceProposesTheAdjustedPaymentsAndKeepsTheExpectedTotal()
    {
        var harness = new Harness();
        var payload = """{"payments":[{"id":1,"value":100.01}]}""";
        harness.Api.InvoiceOutcome = new SiigoInvoiceOutcome.Rejected([new SiigoError("invalid_total_payments", "Total is 100.00")], 100.00m);

        var rejected = Assert.IsType<SiigoSendResult.Rejected>(
            await harness.Operations.SendAsync(TenantId, ConnectionId, payload, "key-1", CancellationToken.None));

        Assert.Equal(SiigoRejectionKind.PaymentsTotal, rejected.Kind);
        Assert.Equal(100.00m, rejected.ExpectedPaymentsTotal);
        Assert.NotNull(rejected.AdjustedPayload);
        using var adjusted = JsonDocument.Parse(rejected.AdjustedPayload!);
        Assert.Equal(100.00m, adjusted.RootElement.GetProperty("payments")[0].GetProperty("value").GetDecimal());
    }

    [Fact]
    public async Task ADifferenceOfThreePesosIsNotAdjusted()
    {
        var harness = new Harness();
        harness.Api.InvoiceOutcome = new SiigoInvoiceOutcome.Rejected([new SiigoError("invalid_total_payments", "Total is 103.00")], 103.00m);

        var rejected = Assert.IsType<SiigoSendResult.Rejected>(
            await harness.Operations.SendAsync(TenantId, ConnectionId, """{"payments":[{"id":1,"value":100.00}]}""", "key-1", CancellationToken.None));

        Assert.Equal((SiigoRejectionKind.PaymentsTotal, 103.00m), (rejected.Kind, rejected.ExpectedPaymentsTotal));
        Assert.Null(rejected.AdjustedPayload);
    }

    [Theory]
    [InlineData("timeout", SiigoNoAnswerReason.Timeout, true)]
    [InlineData("network", SiigoNoAnswerReason.Network, true)]
    [InlineData("http_429", SiigoNoAnswerReason.RateLimited, true)]
    [InlineData("http_502", SiigoNoAnswerReason.Unavailable, true)]
    [InlineData("http_503", SiigoNoAnswerReason.Unavailable, true)]
    [InlineData("something_new", SiigoNoAnswerReason.Unavailable, true)]
    [InlineData("partner_id_missing", SiigoNoAnswerReason.Unavailable, false)]
    [InlineData("auth_without_token", SiigoNoAnswerReason.Unavailable, false)]
    public async Task SendingWithoutAnAnswerSaysWhyAndWhetherItMayHaveLeft(string reason, SiigoNoAnswerReason expected, bool mayHaveLeft)
    {
        var harness = new Harness();
        harness.Api.InvoiceOutcome = new SiigoInvoiceOutcome.Transient(reason);

        var noAnswer = Assert.IsType<SiigoSendResult.NoAnswer>(
            await harness.Operations.SendAsync(TenantId, ConnectionId, """{"a":1}""", "key-1", CancellationToken.None));

        Assert.Equal((expected, mayHaveLeft), (noAnswer.Reason, noAnswer.MayHaveLeft));
    }

    [Fact]
    public async Task AnAcceptedStampCarriesTheCufe()
    {
        var harness = new Harness();
        harness.Api.StampOutcome = new SiigoStampOutcome.Stamped("cufe-9");

        var stamped = Assert.IsType<SiigoStampResult.Stamped>(await harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));

        Assert.Equal("cufe-9", stamped.Cufe);
    }

    [Fact]
    public async Task ARejectedStampTakesTheErrorsOfTheAnswerOrAsksForThem()
    {
        var harness = new Harness();
        harness.Api.StampOutcome = new SiigoStampOutcome.Rejected([new SiigoError("dian_error_1", "Message of the tax authority")]);
        var fromAnswer = await harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);

        harness.Api.StampOutcome = new SiigoStampOutcome.Rejected([]);
        harness.Api.StampErrors = [new SiigoError("dian_error_2", "Message"), new SiigoError("dian_error_3", "Other")];
        var fromTheErrorsCall = await harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);

        var first = Assert.IsType<SiigoStampResult.Rejected>(fromAnswer);
        Assert.Equal(("dian_error_1", "dian_error_1"), (first.ErrorCode, first.ErrorDetail));
        var second = Assert.IsType<SiigoStampResult.Rejected>(fromTheErrorsCall);
        Assert.Equal(("dian_error_2", "dian_error_2; dian_error_3"), (second.ErrorCode, second.ErrorDetail));
    }

    [Fact]
    public async Task AStampRejectionWithoutErrorsHasNoCode()
    {
        var harness = new Harness();
        harness.Api.StampOutcome = new SiigoStampOutcome.Rejected([]);
        harness.Api.StampErrors = [];

        var rejected = Assert.IsType<SiigoStampResult.Rejected>(
            await harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));

        Assert.Null(rejected.ErrorCode);
    }

    [Fact]
    public async Task AStampThatSiigoCouldNotAnswerHasNoAnswer()
    {
        var harness = new Harness();
        harness.Api.StampOutcome = new SiigoStampOutcome.Rejected([new SiigoError("documents_service", "down")]);
        var outage = await harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);

        harness.Api.StampOutcome = new SiigoStampOutcome.Transient("timeout");
        var transient = await harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);

        Assert.IsType<SiigoStampResult.NoAnswer>(outage);
        Assert.IsType<SiigoStampResult.NoAnswer>(transient);
    }

    [Fact]
    public async Task AStampWithRejectedCredentialsIsAConnectionConflictAndNotARejectionOfTheTaxAuthority()
    {
        var harness = new Harness();
        harness.Api.StampOutcome = new SiigoStampOutcome.Rejected([new SiigoError(SiigoApiErrors.CredentialsRejected, "no")]);

        var failure = await Assert.ThrowsAsync<ResourceConflictException>(
            () => harness.Operations.StampAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));

        Assert.Equal(SiigoErrorCodes.ConnectionUnavailable, failure.Code);
    }

    [Fact]
    public async Task TheLookupMapsAnnulledAcceptedDeletedAndUnreadable()
    {
        var harness = new Harness();

        harness.Api.Lookup = new SiigoInvoiceLookup.Found(true, "Draft");
        var annulled = Assert.IsType<SiigoLookupResult.Found>(await harness.Operations.LookupAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));
        harness.Api.Lookup = new SiigoInvoiceLookup.Found(true, "Accepted");
        var annulledButAccepted = Assert.IsType<SiigoLookupResult.Found>(await harness.Operations.LookupAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));
        harness.Api.Lookup = new SiigoInvoiceLookup.Found(false, null);
        var alive = Assert.IsType<SiigoLookupResult.Found>(await harness.Operations.LookupAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));
        harness.Api.Lookup = new SiigoInvoiceLookup.NotFound();
        var deleted = await harness.Operations.LookupAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);
        harness.Api.Lookup = new SiigoInvoiceLookup.Unrecognized(418);
        var unreadable = Assert.IsType<SiigoLookupResult.Unrecognized>(await harness.Operations.LookupAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None));

        Assert.Equal((true, false), (annulled.Annulled, annulled.AcceptedByTaxAuthority));
        Assert.Equal((true, true), (annulledButAccepted.Annulled, annulledButAccepted.AcceptedByTaxAuthority));
        Assert.Equal((false, false), (alive.Annulled, alive.AcceptedByTaxAuthority));
        Assert.IsType<SiigoLookupResult.Deleted>(deleted);
        Assert.Equal(418, unreadable.Status);
    }

    [Fact]
    public async Task ThePdfIsTheBytesOfSiigo()
    {
        var harness = new Harness();
        harness.Api.Pdf = [0x25, 0x50, 0x44, 0x46];

        var pdf = await harness.Operations.GetPdfAsync(TenantId, ConnectionId, "siigo-1", CancellationToken.None);

        Assert.Equal(new byte[] { 0x25, 0x50, 0x44, 0x46 }, pdf);
        Assert.Equal("siigo-1", harness.Api.PdfRequestedFor);
    }

    [Fact]
    public void TheTimingsOfSiigoAreTheOnesTheRowsAlwaysHad() =>
        Assert.Equal(
            (TimeSpan.FromHours(24), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10)),
            (SiigoInvoicingTimings.Value.SafeResendWindow, SiigoInvoicingTimings.Value.SendLease, SiigoInvoicingTimings.Value.MissingResolutionDelay));

    private sealed class Harness
    {
        public FakeApi Api { get; } = new();

        public RecordingInbox Inbox { get; } = new();

        public SiigoInvoiceInput Input { get; set; } = Order();

        public SiigoSettings? Settings { get; set; } = InvoiceTestData.Settings();

        public ISiigoConnectionDirectory Connections { get; set; } = new ActiveConnections();

        public SiigoInvoicingOperations Operations =>
            new(
                new FakeOrders(Input), new FakeSettings(Settings), Connections, Api, Inbox,
                NullLogger<SiigoInvoicingOperations>.Instance);

        public Task<SiigoPreparation> Prepare(SiigoPreparationMode mode) =>
            Operations.PrepareAsync(TenantId, ConnectionId, Input.OrderId, [], mode, CancellationToken.None);
    }

    private sealed class FakeOrders(SiigoInvoiceInput input) : ISiigoOrderSource
    {
        public Task<SiigoInvoiceInput?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<SiigoInvoiceInput?>(orderId == input.OrderId ? input : null);

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, string siigoInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsMarkedInvoicedAsync(Guid tenantId, Guid orderId, string number, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, SiigoOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSettings(SiigoSettings? settings) : ISiigoSettingsRepository
    {
        public Task<SiigoSettings?> FindByConnectionForInvoiceAsync(
            Guid tenantId, Guid connectionId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            Task.FromResult(settings is not null && settings.ConnectionId == connectionId && settings.TenantId == tenantId ? settings : null);

        public Task<SiigoSettings?> FindOrCreateAsync(Guid tenantId, Guid connectionId, bool withVariantLinks, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoSettings?> FindAsync(Guid tenantId, Guid connectionId, bool withVariantLinks, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoSettings?> FindByCompanyAsync(
            Guid tenantId, Guid companyId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Remove(SiigoSettings settings) => throw new NotSupportedException();

        public Task ReloadAsync(SiigoSettings settings, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ActiveConnections : ISiigoConnectionDirectory
    {
        public Task<SiigoConnectionResolution> ResolveAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(new SiigoConnectionResolution(new SiigoCredentials(connectionId, "user", "key"), null));

        public Task<SiigoConnectionInfo?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoConnectionResolution> ResolveForSetupAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            ResolveAsync(tenantId, connectionId, cancellationToken);

        public Task<IReadOnlyList<SiigoConnectionInfo>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class PausedConnections : ISiigoConnectionDirectory
    {
        public Task<SiigoConnectionResolution> ResolveAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(new SiigoConnectionResolution(null, "paused"));

        public Task<SiigoConnectionInfo?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoConnectionResolution> ResolveForSetupAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(new SiigoConnectionResolution(new SiigoCredentials(connectionId, "user", "key"), null));

        public Task<IReadOnlyList<SiigoConnectionInfo>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>Siigo rechazó la clave: ni operar ni configurar.</summary>
    private sealed class NeedsAttentionConnections : ISiigoConnectionDirectory
    {
        public Task<SiigoConnectionResolution> ResolveAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(new SiigoConnectionResolution(null, "needs_attention"));

        public Task<SiigoConnectionInfo?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoConnectionResolution> ResolveForSetupAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            ResolveAsync(tenantId, connectionId, cancellationToken);

        public Task<IReadOnlyList<SiigoConnectionInfo>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingInbox : ISiigoForeignCityInbox
    {
        public int Reports { get; private set; }

        public Task ReportAsync(Guid tenantId, Guid orderId, SiigoUnlinkedCity city, CancellationToken cancellationToken)
        {
            Reports++;
            return Task.CompletedTask;
        }
    }

    /// <summary>El borde: lo que contesta Siigo. Cada método que la prueba no espera falla.</summary>
    private sealed class FakeApi : ISiigoApi
    {
        public SiigoCustomerRef? ExistingCustomer { get; set; }

        /// <summary>Las llamadas que contestó, de cualquier tipo.</summary>
        public int Calls { get; private set; }

        public int CustomerSearches { get; private set; }

        public int CustomersCreated { get; private set; }

        public SiigoInvoiceOutcome InvoiceOutcome { get; set; } = new SiigoInvoiceOutcome.Transient("timeout");

        public List<(string Json, string Key)> SentKeys { get; } = [];

        public SiigoStampOutcome StampOutcome { get; set; } = new SiigoStampOutcome.Transient("timeout");

        public IReadOnlyList<SiigoError> StampErrors { get; set; } = [];

        public SiigoInvoiceLookup Lookup { get; set; } = new SiigoInvoiceLookup.Unrecognized(null);

        public byte[] Pdf { get; set; } = [];

        public string? PdfRequestedFor { get; private set; }

        public Task<SiigoCustomerRef?> FindCustomerAsync(SiigoCredentials credentials, string identification, CancellationToken cancellationToken)
        {
            Calls++;
            CustomerSearches++;
            return Task.FromResult(ExistingCustomer);
        }

        public Task<SiigoCustomerRef> CreateCustomerAsync(SiigoCredentials credentials, SiigoCustomerRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            CustomersCreated++;
            return Task.FromResult(new SiigoCustomerRef("c-new", request.Identification));
        }

        public Task<SiigoInvoiceOutcome> CreateInvoiceAsync(
            SiigoCredentials credentials, SiigoInvoiceRequest request, string idempotencyKey, CancellationToken cancellationToken)
        {
            Calls++;
            SentKeys.Add((request.Json, idempotencyKey));
            return Task.FromResult(InvoiceOutcome);
        }

        public Task<SiigoStampOutcome> StampInvoiceAsync(SiigoCredentials credentials, string siigoInvoiceId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(StampOutcome);
        }

        public Task<IReadOnlyList<SiigoError>> GetStampErrorsAsync(SiigoCredentials credentials, string siigoInvoiceId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(StampErrors);
        }

        public Task<SiigoInvoiceLookup> GetInvoiceAsync(SiigoCredentials credentials, string siigoInvoiceId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Lookup);
        }

        public Task<byte[]> GetInvoicePdfAsync(SiigoCredentials credentials, string siigoInvoiceId, CancellationToken cancellationToken)
        {
            Calls++;
            PdfRequestedFor = siigoInvoiceId;
            return Task.FromResult(Pdf);
        }

        public Task<IReadOnlyList<SiigoOption>> ListDocumentTypesAsync(SiigoCredentials credentials, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoUser>> ListUsersAsync(SiigoCredentials credentials, bool refresh, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoOption>> ListCostCentersAsync(SiigoCredentials credentials, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoOption>> ListWarehousesAsync(SiigoCredentials credentials, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoOption>> ListPaymentTypesAsync(SiigoCredentials credentials, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoTaxOption>> ListTaxesAsync(SiigoCredentials credentials, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoPage<SiigoProductOption>> SearchProductsAsync(
            SiigoCredentials credentials, string? code, int page, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoProductOption>> ListActiveProductsAsync(
            SiigoCredentials credentials, bool refresh, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
