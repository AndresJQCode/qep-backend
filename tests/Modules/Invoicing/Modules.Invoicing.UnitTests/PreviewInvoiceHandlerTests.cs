using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>La factura armada sin mandarla: sus borradores con los pagos, o lo que falta, o lo que no cuadra. El borde es el proveedor, así que
/// lo que se le pide (modo y pagos) es parte del comportamiento.</summary>
public sealed class PreviewInvoiceHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AReadyOrderShowsEachDraftWithItsPayments()
    {
        var proofId = Guid.CreateVersion7();
        InvoicePreparationRequest? asked = null;
        var harness = new Harness(request =>
        {
            asked = request;
            return new InvoicePreparation.Ready(
                [
                    new PreparedInvoice(
                        InvoiceKind.Order, """{"a":1}""", 35_700m,
                        [new PreparedPayment(proofId, "5101", 35_700m, new DateOnly(2026, 12, 15))], new PreparedInvoiceDetail([], [], string.Empty)),
                ],
                OrderVersion: 3);
        });

        var preview = await harness.AskAsync();

        var draft = Assert.Single(preview.Drafts);
        Assert.Equal(("Order", 35_700m), (draft.Kind, draft.Total));
        Assert.Equal(new InvoiceDraftPaymentDto(proofId, "5101", 35_700m, new DateOnly(2026, 12, 15)), Assert.Single(draft.Payments));
        Assert.Empty(preview.Missing);
        Assert.Null(preview.TotalsMismatch);
        Assert.Equal((InvoicePreparationMode.Preview, ConnectionId, OrderId), (asked!.Mode, asked.ConnectionId, asked.OrderId));
        Assert.Empty(asked.Payments);
    }

    [Fact]
    public async Task NotReadyAndTotalsMismatchAreAnswersNotErrors()
    {
        var notReady = await new Harness(_ => new InvoicePreparation.NotReady([new InvoiceMissing("variant_unlinked", "v1", "Aceite")]))
            .AskAsync();
        var mismatch = await new Harness(_ => new InvoicePreparation.TotalsMismatch(100m, 98m)).AskAsync();

        Assert.Empty(notReady.Drafts);
        Assert.Equal(new InvoiceMissingDto("variant_unlinked", "v1", "Aceite"), Assert.Single(notReady.Missing));
        Assert.Null(notReady.TotalsMismatch);
        Assert.Empty(mismatch.Drafts);
        Assert.Empty(mismatch.Missing);
        Assert.Equal(new InvoiceTotalsMismatchDto(100m, 98m), mismatch.TotalsMismatch);
    }

    [Theory]
    [InlineData("no_company", "invoicing.invoice.no_company")]
    [InlineData("no_assignment", "invoicing.invoice.no_connection")]
    [InlineData("currency", "invoicing.invoice.currency_unsupported")]
    [InlineData("not_configured", "invoicing.invoice.no_connection")]
    public async Task TheRefusalsAndMissingSetupAre422(string scenario, string code)
    {
        var refusal = scenario == "currency"
            ? InvoicePreparationRefusal.CurrencyUnsupported
            : InvoicePreparationRefusal.NotConfigured;
        var harness = new Harness(
            _ => new InvoicePreparation.Refused(refusal),
            companyId: scenario == "no_company" ? null : CompanyId,
            assigned: scenario != "no_assignment");

        var failure = await Assert.ThrowsAsync<InvoicingDomainException>(() => harness.AskAsync());

        Assert.Equal(code, failure.Code);
    }

    [Fact]
    public async Task AnOrderThatDoesNotExistIs404()
    {
        var harness = new Harness(_ => throw new NotSupportedException()) { OrderMissing = true };

        var failure = await Assert.ThrowsAsync<ResourceNotFoundException>(() => harness.AskAsync());

        Assert.Equal("order.order.not_found", failure.Code);
    }

    private sealed class Harness
    {
        private readonly FakeAssignmentRepository _assignments = new();
        private readonly ScriptedProvider _provider;
        private readonly Guid? _companyId;

        public bool OrderMissing { get; init; }

        public Harness(
            Func<InvoicePreparationRequest, InvoicePreparation> preparation, bool assigned = true)
            : this(preparation, CompanyId, assigned)
        {
        }

        public Harness(Func<InvoicePreparationRequest, InvoicePreparation> preparation, Guid? companyId, bool assigned)
        {
            _companyId = companyId;
            _provider = new ScriptedProvider("scripted") { Preparation = preparation };
            if (assigned)
            {
                var row = CompanyInvoicingProvider.Create(TenantId, CompanyId, Now);
                row.Assign("scripted", ConnectionId, Now);
                _assignments.Rows.Add(row);
            }
        }

        public Task<InvoicePreviewDto> AskAsync() =>
            new PreviewInvoiceHandler(
                new IssuerContext(TenantId),
                new NoModuleRegistry(),
                new MarkedOrders
                {
                    Order = OrderMissing ? null : new InvoicingOrderRef(OrderId, "COP", _companyId, 1),
                    OrderMissing = OrderMissing,
                },
                _assignments,
                [_provider])
                .HandleAsync(new PreviewInvoiceQuery(TenantId, OrderId), TestContext.Current.CancellationToken);
    }
}
