using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Lo que sellar y resolver hacen <b>después</b> del commit (preguntar por la tanda abierta y, al resolver «existe», marcar el
/// pedido) no puede tumbar la respuesta: la operación ya está guardada (hasta un sellado ante la DIAN) y repetirla respondería 422. Sin
/// la lectura de la tanda el pedido se trata como en cola; sin la marca, la respuesta lo avisa.</summary>
public sealed class InvoiceSavedQueueReadTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<Exception> ReadFailures =>
    [
        new InvalidOperationException("The database is not reachable."),
        // Un plazo de la base, no la cancelación de quien llama.
        new OperationCanceledException(),
    ];

    [Theory]
    [MemberData(nameof(ReadFailures), DisableDiscoveryEnumeration = true)]
    public async Task AStampSavedBeforeTheQueueReadFailsIsAnsweredAsQueued(Exception failure)
    {
        var harness = new Harness(Created(), new FailingBatches(failure));

        var stamped = await harness.Stamp(TestContext.Current.CancellationToken);

        Assert.Equal(("Stamped", false, false), (stamped.Status, stamped.CanResend, stamped.OrderMarkFailed));
        Assert.Equal(1, harness.UnitOfWork.Commits);
        // En cola no se pregunta por la marca: el worker puede estar marcando el pedido.
        Assert.Equal(0, harness.Orders.MarkReads);
        Assert.Equal(LogLevel.Warning, Assert.Single(harness.StampLog.Levels));
    }

    [Fact]
    public async Task AStampWhoseQueueReadAnswersStillWarnsAboutTheMissingMark()
    {
        var harness = new Harness(Created(), new FailingBatches(null));

        var stamped = await harness.Stamp(TestContext.Current.CancellationToken);

        Assert.True(stamped.OrderMarkFailed);
        Assert.Empty(harness.StampLog.Levels);
    }

    [Fact]
    public async Task AnExistsResolutionSavedBeforeTheQueueReadFailsIsAnsweredAsQueued()
    {
        var harness = new Harness(Unanswered(), new FailingBatches(new InvalidOperationException("down")));

        var resolved = await harness.Resolve("exists", "FV-1-777", TestContext.Current.CancellationToken);

        Assert.Equal(("Created", false, false), (resolved.Status, resolved.CanResend, resolved.OrderMarkFailed));
        Assert.Equal(1, harness.UnitOfWork.Commits);
        Assert.Equal(LogLevel.Warning, Assert.Single(harness.ResolveLog.Levels));
    }

    // «No existe» pregunta dos veces: dentro de la transacción (la guarda) y, ya guardado, para la respuesta.
    [Fact]
    public async Task AMissingResolutionSavedBeforeTheQueueReadFailsIsAnswered()
    {
        var harness = new Harness(Unanswered(), new FailingBatches(new InvalidOperationException("down"), answeredReads: 1));

        var resolved = await harness.Resolve("missing", null, TestContext.Current.CancellationToken);

        Assert.Equal("Failed", resolved.Status);
        Assert.Equal(1, harness.UnitOfWork.Commits);
    }

    // La guarda va antes del commit: si no se puede preguntar, no se guarda nada y el error sube.
    [Fact]
    public async Task AMissingResolutionWhoseGuardCannotBeReadSavesNothing()
    {
        var harness = new Harness(Unanswered(), new FailingBatches(new InvalidOperationException("down")));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Resolve("missing", null, TestContext.Current.CancellationToken));

        Assert.Equal(0, harness.UnitOfWork.Commits);
    }

    // Quien llama ya se fue: no hay a quién responder, así que la cancelación sube como en el resto de las lecturas del módulo.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancellationOfTheCallerStillPropagates(bool resolve)
    {
        using var caller = new CancellationTokenSource();
        var batches = new FailingBatches(new OperationCanceledException(caller.Token), onRead: caller.Cancel);
        var harness = new Harness(resolve ? Unanswered() : Created(), batches);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => resolve ? harness.Resolve("exists", "FV-1-777", caller.Token) : harness.Stamp(caller.Token));

        Assert.Equal(1, harness.UnitOfWork.Commits);
    }

    public static TheoryData<Exception> MarkFailures =>
    [
        // El pedido se anuló o alguien lo marcó a mano; otra escritura ganó dos veces; la base no contestó a tiempo.
        new InvoicingDomainException("order.order.cancelled", "The order was cancelled."),
        new RequestConcurrencyException("concurrency.conflict", "The order changed."),
        new InvalidOperationException("The database is not reachable."),
        new OperationCanceledException(),
    ];

    // La resolución ya está guardada: que el pedido no se pueda marcar se avisa, no se responde con un error que al repetir da 422.
    [Theory]
    [MemberData(nameof(MarkFailures), DisableDiscoveryEnumeration = true)]
    public async Task AnExistsResolutionWhoseOrderCannotBeMarkedSaysTheMarkFailed(Exception failure)
    {
        var harness = new Harness(Unanswered(), new FailingBatches(null));
        harness.Orders.MarkFailure = failure;

        var resolved = await harness.Resolve("exists", "FV-1-777", TestContext.Current.CancellationToken);

        Assert.Equal(("Created", "FV-1-777", true), (resolved.Status, resolved.Number, resolved.OrderMarkFailed));
        Assert.Equal(1, harness.UnitOfWork.Commits);
        Assert.Equal(LogLevel.Warning, Assert.Single(harness.ResolveLog.Levels));
    }

    // Con el pedido en una tanda no se avisa, como en las demás lecturas: el worker vuelve a marcarlo y su ítem dice si no pudo.
    [Fact]
    public async Task AnOrderHeldByABatchDoesNotWarnAboutTheMarkThatFailed()
    {
        var harness = new Harness(Unanswered(), new FailingBatches(null, heldBy: Guid.CreateVersion7()));
        harness.Orders.MarkFailure = new InvalidOperationException("down");

        var resolved = await harness.Resolve("exists", "FV-1-777", TestContext.Current.CancellationToken);

        Assert.Equal(("Created", false), (resolved.Status, resolved.OrderMarkFailed));
        Assert.Equal(0, harness.Orders.MarkReads);
        Assert.Equal(LogLevel.Warning, Assert.Single(harness.ResolveLog.Levels));
    }

    [Fact]
    public async Task ACancellationOfTheCallerWhileMarkingStillPropagates()
    {
        using var caller = new CancellationTokenSource();
        var harness = new Harness(Unanswered(), new FailingBatches(null));
        harness.Orders.MarkFailure = new OperationCanceledException(caller.Token);
        harness.Orders.OnMark = caller.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.Resolve("exists", "FV-1-777", caller.Token));

        Assert.Equal(1, harness.UnitOfWork.Commits);
    }

    private static Invoice Pending() =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, InvoiceFixtures.Provider, ConnectionId, OrderId, InvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(),
            Now.AddHours(-1), InvoiceFixtures.Timings);

    private static Invoice Created()
    {
        var row = Pending();
        row.MarkCreated("siigo-1", "FV-1-123", 100m, null, Now.AddMinutes(-30));
        return row;
    }

    private static Invoice Unanswered()
    {
        var row = Pending();
        row.BeginSend(Now.AddMinutes(-30));
        row.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Now.AddMinutes(-30));
        return row;
    }

    private sealed class Harness(Invoice row, FailingBatches batches)
    {
        public Orders Orders { get; } = new();

        public UnitOfWork UnitOfWork { get; } = new();

        public RecordingLogger<StampInvoiceHandler> StampLog { get; } = new();

        public RecordingLogger<ResolveInvoiceHandler> ResolveLog { get; } = new();

        private static FakeInvoiceRepository Repository(Invoice row)
        {
            var repository = new FakeInvoiceRepository();
            repository.Add(row);
            return repository;
        }

        public Task<InvoiceDto> Stamp(CancellationToken cancellationToken) =>
            new StampInvoiceHandler(
                new IssuerContext(TenantId),
                new NoModuleRegistry(),
                [new ScriptedProvider { Stamp = _ => new InvoiceStampResult.Stamped("cufe") }],
                Repository(row),
                UnitOfWork,
                new FixedClock(),
                new StampInvoiceValidator(),
                batches,
                Orders,
                new InvoiceDtoReader([new ScriptedProvider { Stamp = _ => new InvoiceStampResult.Stamped("cufe") }], new InvoicingStoredCodes([])),
                StampLog).HandleAsync(new StampInvoiceCommand(TenantId, OrderId, null), cancellationToken);

        public Task<InvoiceDto> Resolve(string outcome, string? number, CancellationToken cancellationToken) =>
            new ResolveInvoiceHandler(
                new IssuerContext(TenantId),
                new NoModuleRegistry(),
                new FixedMembership(),
                Orders,
                Repository(row),
                UnitOfWork,
                new FakeAuditPublisher(new EventLog()),
                new FixedClock(),
                new ResolveInvoiceValidator(),
                batches,
                new InvoiceDtoReader([], new InvoicingStoredCodes([])),
                ResolveLog).HandleAsync(
                    new ResolveInvoiceCommand(TenantId, OrderId, null, outcome, number), cancellationToken);
    }

    /// <param name="failure">Lo que lanza la lectura de la tanda abierta; <c>null</c> contesta <paramref name="heldBy"/>.</param>
    /// <param name="answeredReads">Cuántas lecturas contesta bien antes de empezar a fallar.</param>
    /// <param name="heldBy">La tanda que tiene el pedido; <c>null</c> es ninguna.</param>
    private sealed class FailingBatches(Exception? failure, int answeredReads = 0, Action? onRead = null, Guid? heldBy = null)
        : IInvoiceBatchRepository
    {
        private int _reads;

        public Task<Guid?> FindOpenBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
        {
            onRead?.Invoke();
            return failure is null || _reads++ < answeredReads
                ? Task.FromResult(heldBy)
                : Task.FromException<Guid?>(failure);
        }

        public void Add(InvoiceBatch batch) => throw new NotSupportedException();

        public Task<InvoiceBatch?> FindAsync(Guid tenantId, Guid batchId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListOpenOrderIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<InvoiceBatch> Items, int Total)> SearchAsync(
            Guid tenantId, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>El pedido nunca confirma la marca.</summary>
    private sealed class Orders : IInvoicingOrders
    {
        public int MarkReads { get; private set; }

        public Task<bool> IsMarkedInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken)
        {
            MarkReads++;
            return Task.FromResult(false);
        }

        /// <summary>Lo que lanza marcar el pedido; <c>null</c> lo marca.</summary>
        public Exception? MarkFailure { get; set; }

        public Action? OnMark { get; set; }

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken)
        {
            OnMark?.Invoke();
            return MarkFailure is null ? Task.CompletedTask : Task.FromException(MarkFailure);
        }

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixedMembership : IMembershipDirectory
    {
        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(Guid.CreateVersion7());

        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnitOfWork : IInvoicingUnitOfWork
    {
        public int Commits { get; private set; }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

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
                owner.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Levels.Add(logLevel);
    }
}
