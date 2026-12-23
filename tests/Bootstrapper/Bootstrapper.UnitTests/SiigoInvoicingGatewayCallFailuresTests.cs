using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Siigo.Application.CallFailures;

namespace Bootstrapper.UnitTests;

/// <summary>La ruta vieja de llamadas fallidas de Siigo pide la lista de Facturación electrónica con los mismos filtros y sólo las de
/// Siigo.</summary>
public sealed class SiigoInvoicingGatewayCallFailuresTests
{
    [Fact]
    public async Task TheFilterReachesTheInvoicingListWithTheSiigoProvider()
    {
        var tenantId = Guid.CreateVersion7();
        var dispatcher = new CapturingDispatcher();
        var gateway = new SiigoInvoicingGateway(dispatcher, new UnusedBatches());

        await gateway.ListCallFailuresAsync(
            tenantId,
            new SiigoCallFailureFilter("InvoiceCreate", "502", "2026-12-01", "2026-12-15T23:59:59-05:00", "2", "25"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            new ListInvoicingCallFailuresQuery(
                tenantId, "siigo", "InvoiceCreate", "502", "2026-12-01", "2026-12-15T23:59:59-05:00", "2", "25"),
            dispatcher.Query);
    }

    private sealed class CapturingDispatcher : IRequestDispatcher
    {
        public object? Query { get; private set; }

        public Task<TResponse> SendAsync<TResponse>(ICommand<TResponse> command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TResponse> QueryAsync<TResponse>(IQuery<TResponse> query, CancellationToken cancellationToken = default)
        {
            Query = query;
            return Task.FromResult((TResponse)(object)new InvoicingCallFailurePageDto([], 0, 2, 25));
        }
    }

    private sealed class UnusedBatches : IInvoiceBatchRepository
    {
        public void Add(InvoiceBatch batch) => throw new NotSupportedException();

        public Task<InvoiceBatch?> FindAsync(Guid tenantId, Guid batchId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListOpenOrderIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> FindOpenBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<InvoiceBatch> Items, int Total)> SearchAsync(
            Guid tenantId, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
