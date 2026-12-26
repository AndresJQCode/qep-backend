using Microsoft.Extensions.Logging.Abstractions;
using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// CA-4 (spec 2026-12-15 facturas y tandas): una factura nueva toma el proveedor, la conexión y los plazos de la asignación vigente de la
/// empresa; todo lo que vuelve a hablar de una fila que ya existe usa los de la fila, aunque la empresa haya cambiado de proveedor.
/// </summary>
public sealed class IssueInvoiceProviderPinningTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly InvoiceTimings OtherTimings = new(TimeSpan.FromHours(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3));

    private readonly FakeInvoiceRepository _invoices = new();
    private readonly FakeAssignmentRepository _assignments = new();

    private void Assign(string providerKey, Guid connectionId)
    {
        var row = CompanyInvoicingProvider.Create(TenantId, CompanyId, Now);
        row.Assign(providerKey, connectionId, Now);
        _assignments.Add(row);
    }

    private Task<IReadOnlyList<InvoiceDto>> IssueAsync(params IInvoicingProvider[] providers) =>
        new IssueInvoiceHandler(
            new IssuerContext(TenantId),
            new NoModuleRegistry(),
            new Membership(),
            new Orders(),
            _assignments,
            providers,
            _invoices,
            new FakeUnitOfWork(new EventLog()),
            new FakeAuditPublisher(new EventLog()),
            new FakeClock(Now),
            new IssueInvoiceValidator(),
            new InvoiceDtoReader(providers, new InvoicingStoredCodes([])),
            NullLogger<IssueInvoiceHandler>.Instance)
            .HandleAsync(new IssueInvoiceCommand(TenantId, OrderId, null), TestContext.Current.CancellationToken);

    [Fact]
    public async Task ANewInvoiceTakesTheProviderAndConnectionOfTheAssignmentAndItsTimings()
    {
        var connectionId = Guid.CreateVersion7();
        Assign("second", connectionId);
        var chosen = new Provider("second") { Timings = OtherTimings };

        await IssueAsync(new Provider("first"), chosen);

        var row = Assert.Single(_invoices.Rows);
        Assert.Equal(("second", connectionId), (row.ProviderKey, row.ConnectionId));
        Assert.Equal(OtherTimings, new InvoiceTimings(row.StaleAfter, row.SendLease, row.MissingResolutionDelay));
        Assert.Equal([connectionId], chosen.Sent.Select(request => request.ConnectionId));
    }

    [Fact]
    public async Task ResumingSendsThroughTheRowsProviderEvenIfTheCompanyMoved()
    {
        var rowConnection = Guid.CreateVersion7();
        var pending = Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, "first", rowConnection, OrderId, InvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(),
            Now.AddMinutes(-30), InvoiceFixtures.Timings);
        _invoices.Add(pending);
        Assign("second", Guid.CreateVersion7());
        var original = new Provider("first");
        var current = new Provider("second");

        await IssueAsync(original, current);

        Assert.Equal([rowConnection], original.Sent.Select(request => request.ConnectionId));
        Assert.Empty(current.Sent);
        Assert.Empty(current.Prepared);
    }

    [Fact]
    public async Task AnUnknownProviderKeyIsConnectionUnavailable()
    {
        var pending = Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, "gone", Guid.CreateVersion7(), OrderId, InvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(),
            Now.AddMinutes(-30), InvoiceFixtures.Timings);
        _invoices.Add(pending);
        var current = new Provider("second");

        var error = await Assert.ThrowsAsync<InvoicingConnectionUnavailableException>(() => IssueAsync(current));

        Assert.Equal("invoicing.connection_unavailable", error.Code);
        Assert.Empty(current.Sent);
        Assert.Equal(0, pending.Attempts);
    }

    [Fact]
    public async Task ResumingWithAnUnusableConnectionLeavesTheRowUntouched()
    {
        var claimedAt = Now.AddMinutes(-30);
        var pending = Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, "first", Guid.CreateVersion7(), OrderId, InvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(),
            claimedAt, InvoiceFixtures.Timings);
        // Un envío cortado: su reclamo venció sin resultado. Recuperarlo también escribe la fila.
        pending.BeginSend(claimedAt);
        _invoices.Add(pending);
        var provider = new Provider("first") { Unusable = true };

        await Assert.ThrowsAsync<InvoicingConnectionUnavailableException>(() => IssueAsync(provider));

        Assert.Equal((1, claimedAt, claimedAt), (pending.Attempts, pending.UpdatedAt, pending.SendingSince));
        Assert.Null(pending.UnansweredAt);
        Assert.Empty(provider.Sent);
    }

    [Fact]
    public async Task TheRowKeepsTheOrderVersionItsDraftWasBuiltFrom()
    {
        Assign("first", Guid.CreateVersion7());

        // El pedido cambió entre la primera lectura (versión 7) y la del proveedor.
        await IssueAsync(new Provider("first") { PreparedVersion = 8 });

        Assert.Equal(8, Assert.Single(_invoices.Rows).OrderVersion);
    }

    private sealed class Membership : IMembershipDirectory
    {
        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(Guid.CreateVersion7());

        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Orders : IInvoicingOrders
    {
        public Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<InvoicingOrderRef?>(new InvoicingOrderRef(orderId, "COP", CompanyId, 7));

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => Task.FromResult<long?>(7);

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> IsMarkedInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Provider(string key) : IInvoicingProvider
    {
        public string Key { get; } = key;

        public string Name => Key;

        public InvoicingCallFailureProfile CallFailures { get; } = new(["Send"], [new("X-Test-Key", "<TEST_KEY>")]);

        public InvoiceTimings Timings { get; init; } = InvoiceFixtures.Timings;

        public List<InvoicePreparationRequest> Prepared { get; } = [];

        public List<InvoiceSendRequest> Sent { get; } = [];

        public bool Unusable { get; init; }

        public long PreparedVersion { get; init; } = 7;

        public Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Unusable
                ? Task.FromException(new InvoicingConnectionUnavailableException("The connection cannot be used (paused)."))
                : Task.CompletedTask;

        public Task<InvoicePreparationRefusal?> RefusalForAsync(
            Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<InvoicePreparation> PrepareProjectChargeAsync(
            ProjectChargePreparationRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken)
        {
            Prepared.Add(request);
            return Task.FromResult<InvoicePreparation>(
                new InvoicePreparation.Ready([new PreparedInvoice(InvoiceKind.Order, """{"a":1}""", 100m, [], new PreparedInvoiceDetail([], [], string.Empty))], PreparedVersion));
        }

        public Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken cancellationToken)
        {
            Sent.Add(request);
            return Task.FromResult<InvoiceSendResult>(new InvoiceSendResult.Created("p-1", "FV-1-1", 100m, null));
        }

        public Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
