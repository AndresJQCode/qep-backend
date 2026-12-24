using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Lo que la DIAN ya contestó no se deshace: si el llamador se detiene después de la respuesta del proveedor, el sellado (aceptado o
/// rechazado) se guarda y se confirma igual. Lo afirmado es lo que quedó guardado y confirmado, no qué token recibió cada llamada.</summary>
public sealed class StampInvoiceHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ADianAcceptanceIsSavedEvenIfTheCallerIsStopping()
    {
        using var caller = new CancellationTokenSource();
        var row = Created();
        var unitOfWork = new UnitOfWork(row);

        var stamped = await Handler(row, unitOfWork, new InvoiceStampResult.Stamped("cufe-1"), caller)
            .HandleAsync(new StampInvoiceCommand(TenantId, OrderId, null), caller.Token);

        Assert.Equal("Stamped", stamped.Status);
        Assert.Equal(1, unitOfWork.Commits);
        var saved = Assert.Single(unitOfWork.Saved);
        Assert.Equal((InvoiceStatus.Stamped, "cufe-1"), (saved.Status, saved.Cufe));
    }

    [Fact]
    public async Task ADianRejectionIsSavedEvenIfTheCallerIsStopping()
    {
        using var caller = new CancellationTokenSource();
        var row = Created();
        var unitOfWork = new UnitOfWork(row);

        var stamped = await Handler(row, unitOfWork, new InvoiceStampResult.Rejected("stamp_rejected", "stamp_rejected"), caller)
            .HandleAsync(new StampInvoiceCommand(TenantId, OrderId, null), caller.Token);

        Assert.Equal("StampRejected", stamped.Status);
        Assert.Equal(1, unitOfWork.Commits);
        var saved = Assert.Single(unitOfWork.Saved);
        Assert.Equal((InvoiceStatus.StampRejected, "stamp_rejected"), (saved.Status, saved.ErrorCode));
    }

    [Fact]
    public async Task ARejectionWithoutAProviderCodeIsStoredAsStampRejected()
    {
        using var caller = new CancellationTokenSource();
        var row = Created();
        var unitOfWork = new UnitOfWork(row);

        await Handler(row, unitOfWork, new InvoiceStampResult.Rejected(null, ""), caller)
            .HandleAsync(new StampInvoiceCommand(TenantId, OrderId, null), caller.Token);

        var saved = Assert.Single(unitOfWork.Saved);
        Assert.Equal((InvoiceStatus.StampRejected, "invoicing.invoice.stamp_rejected"), (saved.Status, saved.ErrorCode));
    }

    // El llamador se detiene justo al llegar la respuesta.
    private static StampInvoiceHandler Handler(
        Invoice row, UnitOfWork unitOfWork, InvoiceStampResult result, CancellationTokenSource caller)
    {
        var provider = new ScriptedProvider
        {
            Stamp = _ =>
            {
                caller.Cancel();
                return result;
            },
        };
        var invoices = new FakeInvoiceRepository();
        invoices.Add(row);
        return new StampInvoiceHandler(
            new IssuerContext(TenantId),
            new NoModuleRegistry(),
            InvoicingDoubles.Access(),
            [provider],
            invoices,
            unitOfWork,
            new FakeClock(Now),
            new StampInvoiceValidator(),
            new NoBatches(),
            new MarkedOrders(),
            new InvoiceDtoReader([provider], new InvoicingStoredCodes([])),
            NullLogger<StampInvoiceHandler>.Instance);
    }

    private static Invoice Created()
    {
        var row = Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, InvoiceFixtures.Provider, ConnectionId, OrderId, InvoiceKind.Order, """{"a":1}""", 7,
            Guid.CreateVersion7(), Now.AddHours(-1), InvoiceFixtures.Timings);
        row.MarkCreated("p-1", "FV-1-123", 100m, null, Now.AddMinutes(-30));
        return row;
    }

    /// <summary>Como EF y Npgsql: con el token ya cancelado, guardar y confirmar lanzan. Anota lo que vio guardar.</summary>
    private sealed class UnitOfWork(Invoice row) : IInvoicingUnitOfWork
    {
        public int Commits { get; private set; }

        public List<(InvoiceStatus Status, string? Cufe, string? ErrorCode)> Saved { get; } = [];

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Saved.Add((row.Status, row.Cufe, row.ErrorCode));
            return Task.CompletedTask;
        }

        public Task<IInvoicingTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IInvoicingTransaction>(new Transaction(this));

        public Task LockProjectChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task LockAssignmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) => Task.CompletedTask;

        private sealed class Transaction(UnitOfWork owner) : IInvoicingTransaction
        {
            public Task CommitAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                owner.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
