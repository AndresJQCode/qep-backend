using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// Lo que las lecturas de tandas calculan de un pedido que quedó por confirmar y cuya factura ya existe (decidido el 2026-11-25): con la
/// de flete todavía <c>Pending</c> no se lee facturado, y el detalle avisa si el pedido no lleva la marca.
/// </summary>
public sealed class InvoiceBatchReadTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TheDetailShowsFreightPendingWhenTheOrderInvoiceExistsAndTheFreightDidNotLeave()
    {
        var detail = await new Harness(Resolved(), Freight()).DetailAsync();

        var item = Assert.Single(detail.Items);
        Assert.Equal(("Failed", "invoicing.invoice.freight_pending"), (item.Status, item.ErrorCode));
        Assert.Equal((0, 1), (detail.Invoiced, detail.Failed));
    }

    [Fact]
    public async Task TheListCountsThatOrderAsFailed()
    {
        var page = await new Harness(Resolved(), Freight()).ListAsync();

        var counts = Assert.Single(page.Items).StatusCounts;
        Assert.Equal(1, counts.Single(count => count.Status == "Failed").Count);
        Assert.Equal(0, counts.Single(count => count.Status == "Invoiced").Count);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task TheDetailSaysWhetherAResolvedOrderCarriesTheMark(bool marked, bool orderMarkFailed)
    {
        var harness = new Harness(Resolved()) { Marked = marked };

        var item = Assert.Single((await harness.DetailAsync()).Items);

        Assert.Equal(("Invoiced", orderMarkFailed), (item.Status, item.OrderMarkFailed));
    }

    [Fact]
    public async Task TheDetailAlsoWarnsOfTheMarkWhenTheFreightIsPending()
    {
        var item = Assert.Single((await new Harness(Resolved(), Freight()) { Marked = false }.DetailAsync()).Items);

        Assert.True(item.OrderMarkFailed);
    }

    // El worker puede estar marcándolo: ni se pregunta ni se avisa.
    [Fact]
    public async Task AQueuedOrderIsNotAskedForItsMark()
    {
        var harness = new Harness(Resolved()) { Marked = false, Queued = true };

        var item = Assert.Single((await harness.DetailAsync()).Items);

        Assert.False(item.OrderMarkFailed);
        Assert.Equal(0, harness.MarkReads);
    }

    [Fact]
    public async Task AnOrderStillToConfirmIsNotAskedForItsMark()
    {
        var harness = new Harness(Unanswered()) { Marked = false };

        var item = Assert.Single((await harness.DetailAsync()).Items);

        Assert.Equal(("ToConfirm", false), (item.Status, item.OrderMarkFailed));
        Assert.Equal(0, harness.MarkReads);
    }

    [Fact]
    public async Task AStoredInvoicedItemWithARejectedFreightReadsFailedInTheDetailAndTheList()
    {
        var harness = new Harness(Resolved(), Rejected(Freight())) { StoredInvoiced = true };

        var item = Assert.Single((await harness.DetailAsync()).Items);
        var counts = Assert.Single((await harness.ListAsync()).Items).StatusCounts;

        Assert.Equal(("Failed", "invoicing.invoice.freight_not_created"), (item.Status, item.ErrorCode));
        Assert.Equal(1, counts.Single(count => count.Status == "Failed").Count);
        Assert.Equal(0, counts.Single(count => count.Status == "Invoiced").Count);
    }

    // La de flete de un intento anterior del pedido no dice nada de la factura de ahora.
    [Fact]
    public async Task AFreightOlderThanTheOrderInvoiceIsIgnored()
    {
        var older = Rejected(Row(InvoiceKind.Freight, Now.AddDays(-1)));

        var item = Assert.Single((await new Harness(Resolved(), older).DetailAsync()).Items);

        Assert.Equal("Invoiced", item.Status);
    }

    [Fact]
    public async Task TheNewestFreightOfTheOrderInvoiceDecides()
    {
        var first = Rejected(Freight());
        var newest = Row(InvoiceKind.Freight, Now.AddMinutes(-20));
        newest.BeginSend(Now.AddMinutes(-20));
        newest.MarkCreated("id-2", "FV-1-10", 10m, null, Now.AddMinutes(-20));

        var item = Assert.Single((await new Harness(Resolved(), newest, first).DetailAsync()).Items);

        Assert.Equal("Invoiced", item.Status);
    }

    // Spec 2026-11-25 §1: se leía fallido por la de flete; anulada la del pedido, dice la anulación y no vuelve a leerse facturado.
    [Fact]
    public async Task AStoredInvoicedItemWhoseInvoiceWasAnnulledReadsFailedInTheDetailAndTheList()
    {
        var harness = new Harness(Annulled(), Rejected(Freight())) { StoredInvoiced = true, Marked = false };

        var detail = await harness.DetailAsync();
        var counts = Assert.Single((await harness.ListAsync()).Items).StatusCounts;

        var item = Assert.Single(detail.Items);
        Assert.Equal(("Failed", "invoicing.invoice.annulled_by_provider"), (item.Status, item.ErrorCode));
        Assert.Null(item.InvoiceNumber);
        Assert.False(item.OrderMarkFailed);
        Assert.Equal((false, false), (item.CanResend, item.CanResolve));
        Assert.Equal((0, 1), (detail.Invoiced, detail.Failed));
        Assert.Equal(1, counts.Single(count => count.Status == "Failed").Count);
        Assert.Equal(0, counts.Single(count => count.Status == "Invoiced").Count);
        Assert.Equal(0, harness.MarkReads);
    }

    // El pedido se volvió a facturar: el ítem de antes sigue enlazado a su fila anulada y no toma nada de las nuevas.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnItemOfAnAnnulledInvoiceStaysAnnulledAfterTheOrderIsInvoicedAgain(bool storedInvoiced)
    {
        var again = Row(InvoiceKind.Order, Now.AddMinutes(-2));
        again.BeginSend(Now.AddMinutes(-2));
        again.MarkCreated("id-3", "FV-1-11", 100m, null, Now.AddMinutes(-2));
        var freight = Row(InvoiceKind.Freight, Now.AddMinutes(-2));
        var harness = new Harness(Annulled(), again, freight) { StoredInvoiced = storedInvoiced };

        var item = Assert.Single((await harness.DetailAsync()).Items);

        Assert.Equal(("Failed", "invoicing.invoice.annulled_by_provider"), (item.Status, item.ErrorCode));
        Assert.Null(item.InvoiceNumber);
    }

    // Una fila rechazada de un pedido fallido dice con qué Proveedor de facturación se intentó, y la lista la lee.
    [Fact]
    public async Task TheListNamesTheProviderOfALinkedFailedOrder()
    {
        var harness = new Harness(Rejected(Row(InvoiceKind.Order))) { StoredFailed = true };

        var summary = Assert.Single((await harness.ListAsync()).Items);

        Assert.Equal([new InvoicingProviderRefDto("fake", "fake")], summary.Providers);
        Assert.Equal(1, summary.StatusCounts.Single(count => count.Status == "Failed").Count);
    }

    private static Invoice Annulled()
    {
        var row = Unanswered();
        row.MarkCreated("id-1", "FV-1-9", 100m, null, Now.AddMinutes(-5));
        row.MarkAnnulled(false, Now.AddMinutes(-3));
        return row;
    }

    private static Invoice Rejected(Invoice freight)
    {
        freight.MarkRejected("invoicing.invoice.rejected", "invalid_reference", null, Now.AddMinutes(-20));
        return freight;
    }

    private static Invoice Row(InvoiceKind kind, DateTimeOffset? createdAt = null) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, InvoiceFixtures.Provider, Guid.CreateVersion7(), OrderId, kind, """{"a":1}""", 7, Guid.CreateVersion7(),
            createdAt ?? Now.AddHours(-1), InvoiceFixtures.Timings);

    private static Invoice Unanswered()
    {
        var row = Row(InvoiceKind.Order);
        row.BeginSend(Now.AddMinutes(-30));
        row.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Now.AddMinutes(-30));
        return row;
    }

    private static Invoice Resolved()
    {
        var row = Unanswered();
        row.ResolveExists("FV-1-9", Now.AddMinutes(-5));
        return row;
    }

    private static Invoice Freight() => Row(InvoiceKind.Freight);

    // Una tanda de un pedido que quedó por confirmar, enlazada a la primera fila.
    private sealed class Harness : IInvoiceBatchRepository, IInvoiceRepository, IInvoicingOrders, IExecutionContext,
        ITenantModules, IClock
    {
        private readonly Invoice[] _rows;
        private readonly InvoiceBatch _batch;

        public Harness(params Invoice[] rows)
        {
            _rows = rows;
            _batch = InvoiceBatch.Create(Guid.CreateVersion7(), TenantId, SubjectId, [OrderId], Now.AddMinutes(-40));
        }

        /// <summary>El ítem se guardó facturado; si no, por confirmar.</summary>
        public bool StoredInvoiced { get; init; }

        /// <summary>El ítem se guardó fallido, enlazado a la primera fila.</summary>
        public bool StoredFailed { get; init; }

        // Se cierra en la primera lectura, cuando ya se sabe cómo.
        private InvoiceBatch Settled()
        {
            if (StoredFailed)
            {
                _batch.Items[0].MarkFailed("invoicing.invoice.rejected", Now.AddMinutes(-30), _rows[0].Id);
            }
            else if (StoredInvoiced)
            {
                _batch.Items[0].MarkInvoiced("FV-1-9", Now.AddMinutes(-30), _rows[0].Id);
            }
            else
            {
                _batch.Items[0].MarkToConfirm(_rows[0].Id, InvoicingErrorCodes.InvoiceTimeout, Now.AddMinutes(-30));
            }

            return _batch;
        }

        public bool Marked { get; init; } = true;

        public bool Queued { get; init; }

        public int MarkReads { get; private set; }

        public Guid SubjectId { get; } = Guid.CreateVersion7();

        public DateTimeOffset UtcNow => Now;

        TenantId IExecutionContext.TenantId => new(InvoiceBatchReadTests.TenantId);

        public bool HasPermission(string permission) => permission == InvoicingPermissions.InvoiceIssue;

        public Task<InvoiceBatchDto> DetailAsync() =>
            new GetInvoiceBatchHandler(
                this, this, this, this, this, this, new InvoiceDtoReader([], new InvoicingStoredCodes([])),
                NullLogger<GetInvoiceBatchHandler>.Instance)
                .HandleAsync(new GetInvoiceBatchQuery(TenantId, _batch.Id), TestContext.Current.CancellationToken);

        public Task<InvoiceBatchPageDto> ListAsync() =>
            new ListInvoiceBatchesHandler(
                this, this, this, this, this, new ListInvoiceBatchesValidator(),
                new InvoiceDtoReader([], new InvoicingStoredCodes([])))
                .HandleAsync(new ListInvoiceBatchesQuery(TenantId, null, null), TestContext.Current.CancellationToken);

        Task<TenantModuleSet?> ITenantModules.FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantModuleSet?>(null);

        Task<InvoiceBatch?> IInvoiceBatchRepository.FindAsync(
            Guid tenantId, Guid batchId, CancellationToken cancellationToken) => Task.FromResult<InvoiceBatch?>(Settled());

        public Task<(IReadOnlyList<InvoiceBatch> Items, int Total)> SearchAsync(
            Guid tenantId, int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult<(IReadOnlyList<InvoiceBatch>, int)>(([Settled()], 1));

        public Task<IReadOnlyList<Guid>> ListOpenOrderIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(Queued ? [OrderId] : []);

        public Task<Guid?> FindOpenBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        void IInvoiceBatchRepository.Add(InvoiceBatch batch) => throw new NotSupportedException();

        public Task<IReadOnlyList<Invoice>> ListByIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Invoice>>(
                [.. _rows.Where(row => row.TenantId == tenantId && invoiceIds.Contains(row.Id))]);

        public Task<IReadOnlyList<Invoice>> ListFreightAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Invoice>>(
                [
                    .. _rows.Where(row => row.TenantId == tenantId && row.OrderId.HasValue && orderIds.Contains(row.OrderId.Value)
                        && row.Kind == InvoiceKind.Freight),
                ]);

        public Task<IReadOnlyList<Invoice>> ListByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<IReadOnlyList<Invoice>> IInvoiceRepository.ListOpenByConnectionAsync(
            Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<IReadOnlyList<Guid>> IInvoiceRepository.ListLiveProjectChargeIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<IReadOnlyList<string>> IInvoiceRepository.ListAnnulledProjectChargeNumbersAsync(
            Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<IReadOnlyList<Invoice>> IInvoiceRepository.ListByProjectChargeAsync(
            Guid tenantId, Guid projectChargeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        void IInvoiceRepository.Add(Invoice invoice) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, InvoicingOrderLabel>>(new Dictionary<Guid, InvoicingOrderLabel>());

        public Task<bool> IsMarkedInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken)
        {
            MarkReads++;
            return Task.FromResult(Marked);
        }

        public Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
