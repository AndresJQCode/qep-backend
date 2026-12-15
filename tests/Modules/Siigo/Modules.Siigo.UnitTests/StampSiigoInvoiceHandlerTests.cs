using System.Reflection;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Siigo.UnitTests;

/// <summary>Lo que la DIAN ya contestó no se deshace: si el llamador se detiene después de la respuesta de Siigo, el sellado (aceptado o
/// rechazado) se guarda y se confirma igual. Lo afirmado es lo que quedó guardado y confirmado, no qué token recibió cada llamada.</summary>
public sealed class StampSiigoInvoiceHandlerTests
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

        var stamped = await Handler(row, unitOfWork, new SiigoStampOutcome.Stamped("cufe-1"), caller)
            .HandleAsync(new StampSiigoInvoiceCommand(TenantId, OrderId, null), caller.Token);

        Assert.Equal("Stamped", stamped.Status);
        Assert.Equal(1, unitOfWork.Commits);
        var saved = Assert.Single(unitOfWork.Saved);
        Assert.Equal((SiigoInvoiceStatus.Stamped, "cufe-1"), (saved.Status, saved.Cufe));
    }

    [Fact]
    public async Task ADianRejectionIsSavedEvenIfTheCallerIsStopping()
    {
        using var caller = new CancellationTokenSource();
        var row = Created();
        var unitOfWork = new UnitOfWork(row);
        var rejection = new SiigoStampOutcome.Rejected([new SiigoError("stamp_rejected", "The DIAN rejected the invoice.")]);

        var stamped = await Handler(row, unitOfWork, rejection, caller)
            .HandleAsync(new StampSiigoInvoiceCommand(TenantId, OrderId, null), caller.Token);

        Assert.Equal("StampRejected", stamped.Status);
        Assert.Equal(1, unitOfWork.Commits);
        var saved = Assert.Single(unitOfWork.Saved);
        Assert.Equal((SiigoInvoiceStatus.StampRejected, "stamp_rejected"), (saved.Status, saved.ErrorCode));
    }

    private static StampSiigoInvoiceHandler Handler(
        SiigoInvoice row, UnitOfWork unitOfWork, SiigoStampOutcome outcome, CancellationTokenSource caller)
    {
        var api = DispatchProxy.Create<ISiigoApi, StampingApi>();
        var proxy = (StampingApi)(object)api;
        proxy.Outcome = outcome;
        proxy.Caller = caller;
        return new StampSiigoInvoiceHandler(
            new ExecutionContext(),
            new AllModules(),
            new ActiveConnections(),
            api,
            new Invoices(row),
            unitOfWork,
            new FixedClock(),
            new StampSiigoInvoiceValidator(),
            new NoBatches(),
            new Orders(),
            NullLogger<StampSiigoInvoiceHandler>.Instance);
    }

    private static SiigoInvoice Created()
    {
        var row = SiigoInvoice.PendingFor(
            Guid.CreateVersion7(), TenantId, ConnectionId, OrderId, SiigoInvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(),
            Now.AddHours(-1));
        row.MarkCreated("siigo-1", "FV-1-123", 100m, null, Now.AddMinutes(-30));
        return row;
    }

    /// <summary>Como EF y Npgsql: con el token ya cancelado, guardar y confirmar lanzan. Anota lo que vio guardar.</summary>
    private sealed class UnitOfWork(SiigoInvoice row) : ISiigoUnitOfWork
    {
        public int Commits { get; private set; }

        public List<(SiigoInvoiceStatus Status, string? Cufe, string? ErrorCode)> Saved { get; } = [];

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Saved.Add((row.Status, row.Cufe, row.ErrorCode));
            return Task.FromResult(1);
        }

        public Task<ISiigoTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ISiigoTransaction>(new Transaction(this));

        public Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) => Task.CompletedTask;

        private sealed class Transaction(UnitOfWork owner) : ISiigoTransaction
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

    /// <summary>Un <see cref="ISiigoApi"/> que sólo sabe sellar: el llamador se detiene justo al llegar la respuesta.</summary>
    public class StampingApi : DispatchProxy
    {
        public SiigoStampOutcome? Outcome { get; set; }

        public CancellationTokenSource? Caller { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(ISiigoApi.StampInvoiceAsync))
            {
                throw new NotSupportedException(targetMethod?.Name);
            }

            Caller!.Cancel();
            return Task.FromResult(Outcome!);
        }
    }

    // Lo que corre después del commit ignora el token: lo que se prueba es lo guardado, no la lectura de la tanda.
    private sealed class NoBatches : ISiigoInvoiceBatchRepository
    {
        public Task<Guid?> FindOpenBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(null);

        public void Add(SiigoInvoiceBatch batch) => throw new NotSupportedException();

        public Task<SiigoInvoiceBatch?> FindAsync(Guid tenantId, Guid batchId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListOpenOrderIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<SiigoInvoiceBatch> Items, int Total)> SearchAsync(
            Guid tenantId, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Orders : ISiigoOrderSource
    {
        public Task<bool> IsMarkedInvoicedAsync(Guid tenantId, Guid orderId, string number, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, string siigoInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoInvoiceInput?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, SiigoOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ExecutionContext : IExecutionContext
    {
        public Guid SubjectId { get; } = Guid.CreateVersion7();

        public TenantId TenantId { get; } = new(StampSiigoInvoiceHandlerTests.TenantId);

        public bool HasPermission(string permission) => permission == SiigoPermissions.InvoiceIssue;
    }

    private sealed class AllModules : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantModuleSet?>(null);
    }

    private sealed class ActiveConnections : ISiigoConnectionDirectory
    {
        public Task<SiigoConnectionResolution> ResolveAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(new SiigoConnectionResolution(new SiigoCredentials(connectionId, "user", "key"), null));

        public Task<SiigoConnectionInfo?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoConnectionResolution> ResolveForSetupAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoConnectionInfo>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Invoices(SiigoInvoice row) : ISiigoInvoiceRepository
    {
        public Task<IReadOnlyList<SiigoInvoice>> ListByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SiigoInvoice>>([row]);

        public Task<IReadOnlyList<SiigoInvoice>> ListFreightAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoInvoice>> ListByIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoInvoice>> ListOpenByConnectionAsync(
            Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Add(SiigoInvoice invoice) => throw new NotSupportedException();
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }
}
