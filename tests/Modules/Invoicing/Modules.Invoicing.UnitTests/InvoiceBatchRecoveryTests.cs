using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Invoicing.Infrastructure.Batches;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// Spec 2026-11-24 §4: el resultado de un ítem recuperado (lease vencido) o cortado por el apagado, leído de las filas del pedido. Con la
/// del pedido facturada y la de flete todavía <c>Pending</c> no sale facturado (decidido el 2026-11-25).
/// </summary>
public sealed class InvoiceBatchRecoveryTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    // Nunca salió (esperaba a la del pedido), se cortó con el reclamo puesto o se mandó y no tuvo respuesta: el ítem dice siempre lo
    // mismo, que la del pedido existe y falta la de flete. El motivo de la fila de flete se ve en el pedido.
    [Theory]
    [InlineData(InvoiceStatus.Created, "waiting")]
    [InlineData(InvoiceStatus.Created, "claimed")]
    [InlineData(InvoiceStatus.Created, "unanswered")]
    [InlineData(InvoiceStatus.Created, "never-left")]
    [InlineData(InvoiceStatus.Stamped, "waiting")]
    [InlineData(InvoiceStatus.StampRejected, "claimed")]
    public async Task APendingFreightFailsAsFreightPending(InvoiceStatus orderStatus, string freightCase)
    {
        var freight = Pending(InvoiceKind.Freight);
        if (freightCase != "waiting")
        {
            freight.BeginSend(Now.AddMinutes(freightCase == "claimed" ? -1 : -20));
        }

        if (freightCase == "unanswered")
        {
            freight.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Now.AddMinutes(-20));
        }
        else if (freightCase == "never-left")
        {
            freight.MarkTransient(InvoicingErrorCodes.InvoiceUnavailable, Now.AddMinutes(-20));
        }

        var outcome = await RecoverAsync(new OrderMarks(true), Invoiced(orderStatus), freight);

        Assert.Equal(new InvoiceBatchItemOutcome.Failed(InvoicingErrorCodes.InvoiceFreightPending), outcome);
    }

    // Aunque el pedido tampoco lleve la marca: la tanda del reintento la vuelve a poner y las filas del pedido la avisan al leerse.
    [Fact]
    public async Task APendingFreightFailsAlsoWhenTheOrderIsNotMarked()
    {
        var outcome = await RecoverAsync(
            new OrderMarks(false), Invoiced(InvoiceStatus.Created), Pending(InvoiceKind.Freight));

        Assert.Equal(new InvoiceBatchItemOutcome.Failed(InvoicingErrorCodes.InvoiceFreightPending), outcome);
    }

    // Una de flete que no está Pending no cambia lo que pasó con el pedido.
    [Theory]
    [InlineData(InvoiceStatus.Created)]
    [InlineData(InvoiceStatus.Stamped)]
    [InlineData(InvoiceStatus.StampRejected)]
    [InlineData(InvoiceStatus.Rejected)]
    [InlineData(InvoiceStatus.Failed)]
    [InlineData(InvoiceStatus.Unknown)]
    public async Task AFreightThatIsNotPendingLeavesTheItemInvoiced(InvoiceStatus freightStatus)
    {
        var order = Invoiced(InvoiceStatus.Created);
        var freight = Freight(freightStatus);

        var outcome = await RecoverAsync(new OrderMarks(true), order, freight);

        Assert.Equal(freightStatus, freight.Status);
        Assert.Equal(new InvoiceBatchItemOutcome.Invoiced("FV-1-9", order.Id), outcome);
    }

    [Fact]
    public async Task AnOpenOrderInvoiceStaysToConfirmWithAPendingFreight()
    {
        var order = Pending(InvoiceKind.Order);
        order.BeginSend(Now.AddMinutes(-20));

        var outcome = await RecoverAsync(new OrderMarks(true), order, Pending(InvoiceKind.Freight));

        Assert.Equal(new InvoiceBatchItemOutcome.ToConfirm(order.Id, InvoicingErrorCodes.InvoiceInterrupted), outcome);
    }

    private static Invoice Pending(InvoiceKind kind, DateTimeOffset? createdAt = null) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, InvoiceFixtures.Provider, Guid.CreateVersion7(), OrderId, kind, """{"a":1}""", 7, Guid.CreateVersion7(),
            createdAt ?? Now.AddMinutes(-20), InvoiceFixtures.Timings);

    private static Invoice Invoiced(InvoiceStatus status, InvoiceKind kind = InvoiceKind.Order)
    {
        var row = Pending(kind);
        row.BeginSend(Now.AddMinutes(-20));
        row.MarkCreated("id-1", "FV-1-9", 100m, status == InvoiceStatus.Stamped ? "cufe" : null, Now.AddMinutes(-20));
        if (status == InvoiceStatus.StampRejected)
        {
            row.MarkStampRejected("dian.rejected", "Regla 90", Now.AddMinutes(-20));
        }

        return row;
    }

    private static Invoice Freight(InvoiceStatus status)
    {
        if (status is InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected)
        {
            return Invoiced(status, InvoiceKind.Freight);
        }

        var row = Pending(
            InvoiceKind.Freight, status == InvoiceStatus.Unknown ? Now.AddHours(-25) : Now.AddMinutes(-20));
        switch (status)
        {
            case InvoiceStatus.Rejected:
                row.MarkRejected("invoicing.invoice.rejected", "invalid_reference", null, Now.AddMinutes(-20));
                break;
            case InvoiceStatus.Failed:
                row.MarkFailed("invoicing.invoice.order_rejected", "Discarded.", Now.AddMinutes(-20));
                break;
            default:
                row.ExpireIfStale(Now);
                break;
        }

        return row;
    }

    private static async Task<InvoiceBatchItemOutcome> RecoverAsync(OrderMarks orders, params Invoice[] rows)
    {
        var services = new ServiceCollection();
        var invoices = new FakeInvoiceRepository();
        foreach (var row in rows)
        {
            invoices.Add(row);
        }

        services.AddSingleton<IInvoiceRepository>(invoices);
        services.AddSingleton<IInvoicingOrders>(orders);
        await using var provider = services.BuildServiceProvider();
        // La recuperación sólo usa el scope y el log: ni timbre, ni opciones, ni base.
        using var worker = new InvoiceBatchWorker(
            null!,
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new InvoiceBatchOptions()),
            TimeProvider.System,
            NullLogger<InvoiceBatchWorker>.Instance);

        return await worker.RecoverAsync(TenantId, OrderId, TestContext.Current.CancellationToken);
    }

    private sealed class OrderMarks(bool marked) : IInvoicingOrders
    {
        public Task<bool> IsMarkedInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken) => Task.FromResult(marked);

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

        public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
