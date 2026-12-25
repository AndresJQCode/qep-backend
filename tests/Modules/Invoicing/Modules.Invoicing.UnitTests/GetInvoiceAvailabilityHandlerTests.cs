using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Si el pedido se puede facturar ya y con qué. El borde es el proveedor (su negativa y si la conexión sirve); los motivos son los
/// del contrato.</summary>
public sealed class GetInvoiceAvailabilityHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly InvoicingProviderRefDto Scripted = new("scripted", "Proveedor guionado");

    [Fact]
    public async Task ACompanyWithoutProviderIsNotAvailableAndNamesTheCompany()
    {
        var answer = await new Harness().AskAsync();

        Assert.Equal(
            new InvoiceAvailabilityDto(false, "invoicing.invoice.no_connection", null, "Comercial Andina", null), answer);
    }

    [Fact]
    public async Task AnOrderWithoutCompanyIsNoCompany()
    {
        var harness = new Harness { OrderCompanyId = null };
        harness.Assign("scripted");

        var answer = await harness.AskAsync();

        Assert.Equal(new InvoiceAvailabilityDto(false, "invoicing.invoice.no_company", null, null, null), answer);
    }

    [Fact]
    public async Task AnAvailableOrderNamesItsProvider()
    {
        var harness = new Harness();
        harness.Assign("scripted");

        var answer = await harness.AskAsync();

        Assert.Equal(new InvoiceAvailabilityDto(true, null, null, "Comercial Andina", Scripted), answer);
    }

    [Theory]
    [InlineData(InvoicePreparationRefusal.CurrencyUnsupported, "invoicing.invoice.currency_unsupported")]
    [InlineData(InvoicePreparationRefusal.NotConfigured, "invoicing.invoice.no_connection")]
    public async Task TheProviderRefusalsBecomeTheirReasons(object refusal, string reason)
    {
        var harness = new Harness();
        harness.Assign("scripted");
        harness.Provider.Refusal = _ => (InvoicePreparationRefusal)refusal;

        var answer = await harness.AskAsync();

        Assert.Equal(new InvoiceAvailabilityDto(false, reason, null, "Comercial Andina", Scripted), answer);
    }

    [Fact]
    public async Task AnUnusableConnectionIsConnectionUnavailable()
    {
        var harness = new Harness();
        harness.Assign("scripted");
        harness.Provider.Usable = () => throw new InvoicingConnectionUnavailableException("The connection is paused.");

        var answer = await harness.AskAsync();

        Assert.Equal(
            new InvoiceAvailabilityDto(false, "invoicing.connection_unavailable", null, "Comercial Andina", Scripted), answer);
    }

    [Fact]
    public async Task AnUnregisteredProviderIsConnectionUnavailable()
    {
        var harness = new Harness();
        harness.Assign("gone");

        var answer = await harness.AskAsync();

        Assert.Equal(
            new InvoiceAvailabilityDto(
                false, "invoicing.connection_unavailable", null, "Comercial Andina", new InvoicingProviderRefDto("gone", "gone")),
            answer);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheQueuedBatchTravelsInEveryAnswer(bool assigned)
    {
        var batchId = Guid.CreateVersion7();
        var harness = new Harness { OpenBatchId = batchId };
        if (assigned)
        {
            harness.Assign("scripted");
        }

        var answer = await harness.AskAsync();

        Assert.Equal(batchId, answer.QueuedBatchId);
    }

    [Fact]
    public async Task AnotherTenantIsForbidden()
    {
        var harness = new Harness { CallerTenantId = Guid.CreateVersion7() };

        var failure = await Assert.ThrowsAsync<RequestForbiddenException>(() => harness.AskAsync());

        Assert.Equal("authorization.denied", failure.Code);
        Assert.Equal((0, 0), (harness.Assignments.Calls, harness.Companies.Calls));
    }

    [Fact]
    public async Task AnOrderThatDoesNotExistIs404()
    {
        var harness = new Harness { OrderMissing = true };

        var failure = await Assert.ThrowsAsync<ResourceNotFoundException>(() => harness.AskAsync());

        Assert.Equal("order.order.not_found", failure.Code);
    }

    private sealed class Harness
    {
        public Guid CallerTenantId { get; init; } = TenantId;

        public Guid? OrderCompanyId { get; init; } = CompanyId;

        public Guid? OpenBatchId { get; init; }

        public bool OrderMissing { get; init; }

        public ScriptedProvider Provider { get; } = new("scripted")
        {
            Name = "Proveedor guionado",
            Refusal = _ => null,
            Usable = () => { },
        };

        public FakeAssignmentRepository Assignments { get; } = new();

        public FakeCompanyDirectory Companies { get; } = new FakeCompanyDirectory().With(CompanyId, "Comercial Andina", "900123456");

        public void Assign(string providerKey)
        {
            var row = CompanyInvoicingProvider.Create(TenantId, CompanyId, Now);
            row.Assign(providerKey, ConnectionId, Now);
            Assignments.Rows.Add(row);
        }

        public Task<InvoiceAvailabilityDto> AskAsync() =>
            new GetInvoiceAvailabilityHandler(
                new IssuerContext(CallerTenantId),
                new NoModuleRegistry(),
                new MarkedOrders
                {
                    Order = OrderMissing ? null : new InvoicingOrderRef(OrderId, "COP", OrderCompanyId, 1),
                    OrderMissing = OrderMissing,
                },
                Companies,
                Assignments,
                [Provider],
                new NoBatches { Open = OpenBatchId })
                .HandleAsync(new GetInvoiceAvailabilityQuery(TenantId, OrderId), TestContext.Current.CancellationToken);
    }
}
