using Bootstrapper.Copilot;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>Un reenvío que no se puede hacer (conexión, permiso) no deja <c>Failed</c> un pedido cuya factura existe o puede existir:
/// por confirmar o en camino queda por confirmar, enlazado a su fila, y ya creada queda facturado. Con una fila que nunca salió y nadie
/// está mandando, sin fila, o con la del pedido creada y la de flete todavía <c>Pending</c>, sigue fallido.</summary>
public sealed class InvoicingBatchItemInvokerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALostPermissionKeepsAnInvoiceThatMayExistToConfirm(bool unknown)
    {
        var row = unknown ? Unknown() : AwaitingConfirmation();

        var outcome = await InvokeAsync(permitted: false, conflict: null, row);

        Assert.Equal(new InvoiceBatchItemOutcome.ToConfirm(row.Id, InvoicingErrorCodes.InvoiceBatchForbidden), outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnavailableConnectionKeepsAnInvoiceThatMayExistToConfirm(bool unknown)
    {
        var row = unknown ? Unknown() : AwaitingConfirmation();

        var outcome = await InvokeAsync(permitted: true, InvoicingErrorCodes.ConnectionUnavailable, row);

        Assert.Equal(new InvoiceBatchItemOutcome.ToConfirm(row.Id, InvoicingErrorCodes.ConnectionUnavailable), outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowThatNeverLeftStaysFailed(bool permitted)
    {
        var row = Pending(Now.AddMinutes(-20));
        row.BeginSend(Now.AddMinutes(-20));
        row.MarkTransient(InvoicingErrorCodes.InvoiceUnavailable, Now.AddMinutes(-20));

        var outcome = await InvokeAsync(permitted, InvoicingErrorCodes.ConnectionUnavailable, row);

        Assert.Equal(
            new InvoiceBatchItemOutcome.Failed(permitted ? InvoicingErrorCodes.ConnectionUnavailable : InvoicingErrorCodes.InvoiceBatchForbidden),
            outcome);
    }

    // Spec 2026-12-15 (facturación electrónica), CA-2: quien sólo tiene el permiso nuevo también puede emitir la tanda. Pasa la puerta
    // de permiso (el resultado ya no es InvoiceBatchForbidden) y llega a la conexión, que aquí está caída.
    [Fact]
    public async Task OnlyTheInvoicingIssuePermissionIsEnoughToInvoice()
    {
        var outcome = await InvokeAsync(
            permitted: true,
            new ConflictingDispatcher(InvoicingErrorCodes.ConnectionUnavailable),
            new OrderMarks(true),
            [],
            grantedPermission: "invoicing.invoice.issue");

        Assert.Equal(new InvoiceBatchItemOutcome.Failed(InvoicingErrorCodes.ConnectionUnavailable), outcome);
    }

    // El permiso anterior de Siigo ya no deja facturar la tanda de nadie (tarjeta 511).
    [Fact]
    public async Task ARequesterWithOnlyTheOldSiigoPermissionIsForbidden()
    {
        var outcome = await InvokeAsync(
            permitted: true,
            new ConflictingDispatcher(InvoicingErrorCodes.ConnectionUnavailable),
            new OrderMarks(true),
            [],
            grantedPermission: "siigo.invoice.issue");

        Assert.Equal(new InvoiceBatchItemOutcome.Failed("invoicing.batch.forbidden"), outcome);
    }

    // Una empresa sin Proveedor de facturación no frena la tanda: su pedido sale saltado con su código (CA-3).
    [Fact]
    public async Task AnOrderWhoseCompanyHasNoProviderIsSkippedWithItsCode()
    {
        var outcome = await InvokeAsync(
            permitted: true,
            new RefusingDispatcher(InvoicingErrorCodes.InvoiceNoConnection),
            new OrderMarks(true),
            []);

        var skipped = Assert.IsType<InvoiceBatchItemOutcome.Skipped>(outcome);
        Assert.Equal("invoicing.invoice.no_connection", skipped.ErrorCode);
        Assert.Empty(skipped.Missing);
    }

    [Fact]
    public async Task AnOrderWithoutALiveInvoiceStaysFailed()
    {
        var rejected = Pending(Now.AddMinutes(-20));
        rejected.MarkRejected(InvoicingErrorCodes.InvoiceRejected, "invalid_reference", null, Now.AddMinutes(-20));

        var outcome = await InvokeAsync(permitted: false, conflict: null, rejected);

        Assert.Equal(new InvoiceBatchItemOutcome.Failed(InvoicingErrorCodes.InvoiceBatchForbidden), outcome);
    }

    // Un envío en camino, o uno cortado hace menos de 8 min: no se sabe si Siigo la creará, aunque la fila nunca haya quedado sin
    // respuesta.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInvoiceBeingSentStaysToConfirm(bool permitted)
    {
        var row = Pending(Now.AddMinutes(-1));
        row.BeginSend(Now.AddMinutes(-1));

        var outcome = await InvokeAsync(permitted, InvoicingErrorCodes.ConnectionUnavailable, row);

        Assert.Equal(
            new InvoiceBatchItemOutcome.ToConfirm(
                row.Id, permitted ? InvoicingErrorCodes.ConnectionUnavailable : InvoicingErrorCodes.InvoiceBatchForbidden),
            outcome);
    }

    // La factura ya existe y no queda ninguna Pending por mandar: el reenvío sólo volvería a marcar el pedido y no usa la conexión, así
    // que lo que lo frena antes es que quien pidió la tanda ya no pueda facturar. Sin una lectura que confirme la marca, se avisa.
    [Theory]
    [InlineData(InvoiceStatus.Created, true, false)]
    [InlineData(InvoiceStatus.Created, false, true)]
    [InlineData(InvoiceStatus.Stamped, false, true)]
    [InlineData(InvoiceStatus.StampRejected, true, false)]
    public async Task AnInvoicedOrderIsInvoicedAndNotFailed(InvoiceStatus status, bool marked, bool orderMarkFailed)
    {
        var row = Invoiced(status);
        var orders = new OrderMarks(marked);

        var outcome = await InvokeAsync(permitted: false, conflict: null, orders, row);

        Assert.Equal(status, row.Status);
        Assert.Equal(new InvoiceBatchItemOutcome.Invoiced("FV-1-9", row.Id, orderMarkFailed), outcome);
        Assert.Equal([(TenantId, OrderId, "FV-1-9")], orders.Reads);
    }

    [Fact]
    public async Task AnInvoicedOrderWhoseMarkCannotBeReadSaysTheMarkFailed()
    {
        var row = Invoiced(InvoiceStatus.Created);

        var outcome = await InvokeAsync(permitted: false, conflict: null, new OrderMarks(null), row);

        Assert.Equal(new InvoiceBatchItemOutcome.Invoiced("FV-1-9", row.Id, OrderMarkFailed: true), outcome);
    }

    // Una de flete que ya no se reenvía (creada, rechazada, descartada o sin resolver) no cambia lo que pasó con el pedido.
    [Theory]
    [InlineData(InvoiceStatus.Created)]
    [InlineData(InvoiceStatus.Rejected)]
    [InlineData(InvoiceStatus.Failed)]
    [InlineData(InvoiceStatus.Unknown)]
    public async Task AFreightThatIsNotPendingLeavesTheInvoicedOrderInvoiced(InvoiceStatus freightStatus)
    {
        var order = Invoiced(InvoiceStatus.Created);
        var freight = Freight(freightStatus);

        var outcome = await InvokeAsync(permitted: false, conflict: null, order, freight);

        Assert.Equal(freightStatus, freight.Status);
        Assert.Equal(new InvoiceBatchItemOutcome.Invoiced("FV-1-9", order.Id), outcome);
    }

    // La de flete sigue Pending: el reenvío era para mandarla y no se pudo. Decir «facturado» la dejaría sin mandar sin que nadie lo vea.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task APendingFreightThatCannotBeSentFailsAsFreightPending(bool permitted, bool unanswered)
    {
        var order = Invoiced(InvoiceStatus.Created);
        var freight = Pending(Now.AddMinutes(-20), InvoiceKind.Freight);
        if (unanswered)
        {
            freight.BeginSend(Now.AddMinutes(-20));
            freight.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Now.AddMinutes(-20));
        }

        var outcome = await InvokeAsync(permitted, InvoicingErrorCodes.ConnectionUnavailable, order, freight);

        Assert.Equal(new InvoiceBatchItemOutcome.Failed(InvoicingErrorCodes.InvoiceFreightPending), outcome);
    }

    // La emisión contestó: la del pedido existe y la de flete sigue Pending (nunca salió, o salió y no tuvo respuesta). «Facturado» la
    // dejaría sin mandar sin que nadie lo vea. El código dice que la del pedido existe y falta la de flete.
    [Theory]
    [InlineData(InvoiceStatus.Created, "waiting", false)]
    [InlineData(InvoiceStatus.Created, "sending", false)]
    [InlineData(InvoiceStatus.Created, "unanswered", false)]
    [InlineData(InvoiceStatus.Created, "never-left", false)]
    [InlineData(InvoiceStatus.Created, "waiting", true)]
    [InlineData(InvoiceStatus.Stamped, "unanswered", false)]
    [InlineData(InvoiceStatus.StampRejected, "unanswered", true)]
    public async Task AnIssueThatLeavesTheFreightPendingIsNotInvoiced(
        InvoiceStatus orderStatus, string freightCase, bool orderMarkFailed)
    {
        var order = Invoiced(orderStatus);
        var freight = PendingFreight(freightCase);

        var outcome = await IssueAsync(orderMarkFailed, order, freight);

        Assert.Equal(new InvoiceBatchItemOutcome.Failed(InvoicingErrorCodes.InvoiceFreightPending), outcome);
    }

    [Theory]
    [InlineData(InvoiceStatus.Created)]
    [InlineData(InvoiceStatus.Stamped)]
    [InlineData(InvoiceStatus.StampRejected)]
    [InlineData(InvoiceStatus.Rejected)]
    [InlineData(InvoiceStatus.Failed)]
    [InlineData(InvoiceStatus.Unknown)]
    public async Task AnIssueWithAFreightThatIsNotPendingIsInvoiced(InvoiceStatus freightStatus)
    {
        var order = Invoiced(InvoiceStatus.Created);
        var freight = freightStatus is InvoiceStatus.Stamped or InvoiceStatus.StampRejected
            ? Invoiced(freightStatus, InvoiceKind.Freight)
            : Freight(freightStatus);

        var outcome = await IssueAsync(orderMarkFailed: false, order, freight);

        Assert.Equal(freightStatus, freight.Status);
        Assert.Equal(new InvoiceBatchItemOutcome.Invoiced("FV-1-9", order.Id), outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnIssueWithoutAFreightIsInvoicedWithItsMarkWarning(bool orderMarkFailed)
    {
        var order = Invoiced(InvoiceStatus.Created);

        var outcome = await IssueAsync(orderMarkFailed, order);

        Assert.Equal(new InvoiceBatchItemOutcome.Invoiced("FV-1-9", order.Id, orderMarkFailed), outcome);
    }

    // Sin saber si la del pedido existe, la de flete que la espera no cambia nada: la decide una persona.
    [Fact]
    public async Task AnIssueThatLeavesTheOrderInvoiceOpenStaysToConfirm()
    {
        var order = AwaitingConfirmation();

        var outcome = await IssueAsync(orderMarkFailed: false, order, PendingFreight("waiting"));

        Assert.Equal(new InvoiceBatchItemOutcome.ToConfirm(order.Id, InvoicingErrorCodes.InvoiceTimeout), outcome);
    }

    private static Invoice PendingFreight(string freightCase)
    {
        var row = Pending(Now.AddMinutes(-20), InvoiceKind.Freight);
        switch (freightCase)
        {
            case "sending":
                row.BeginSend(Now.AddMinutes(-1));
                break;
            case "unanswered":
                row.BeginSend(Now.AddMinutes(-20));
                row.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Now.AddMinutes(-20));
                break;
            case "never-left":
                row.BeginSend(Now.AddMinutes(-20));
                row.MarkTransient(InvoicingErrorCodes.InvoiceUnavailable, Now.AddMinutes(-20));
                break;
        }

        return row;
    }

    private static Invoice Freight(InvoiceStatus status)
    {
        var row = Pending(status == InvoiceStatus.Unknown ? Now.AddHours(-25) : Now.AddMinutes(-20), InvoiceKind.Freight);
        switch (status)
        {
            case InvoiceStatus.Created:
                row.MarkCreated("id-2", "FV-1-10", 10m, null, Now.AddMinutes(-20));
                break;
            case InvoiceStatus.Rejected:
                row.MarkRejected(InvoicingErrorCodes.InvoiceRejected, "invalid_reference", null, Now.AddMinutes(-20));
                break;
            case InvoiceStatus.Failed:
                row.MarkFailed(InvoicingErrorCodes.InvoiceOrderRejected, "Discarded.", Now.AddMinutes(-20));
                break;
            default:
                row.ExpireIfStale(Now);
                break;
        }

        return row;
    }

    private static Invoice Invoiced(InvoiceStatus status, InvoiceKind kind = InvoiceKind.Order)
    {
        var row = Pending(Now.AddMinutes(-20), kind);
        row.BeginSend(Now.AddMinutes(-20));
        row.MarkCreated("id-1", "FV-1-9", 100m, status == InvoiceStatus.Stamped ? "cufe" : null, Now.AddMinutes(-20));
        if (status == InvoiceStatus.StampRejected)
        {
            row.MarkStampRejected("dian.rejected", "Regla 90", Now.AddMinutes(-20));
        }

        return row;
    }

    private static Invoice Pending(DateTimeOffset createdAt, InvoiceKind kind = InvoiceKind.Order) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, "siigo", Guid.CreateVersion7(), OrderId, kind, """{"a":1}""", 7, Guid.CreateVersion7(), createdAt,
            new InvoiceTimings(TimeSpan.FromHours(24), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10)));

    private static Invoice AwaitingConfirmation()
    {
        var row = Pending(Now.AddMinutes(-20));
        row.BeginSend(Now.AddMinutes(-20));
        row.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Now.AddMinutes(-20));
        return row;
    }

    private static Invoice Unknown()
    {
        var row = Pending(Now.AddHours(-25));
        row.ExpireIfStale(Now);
        return row;
    }

    private static Task<InvoiceBatchItemOutcome> InvokeAsync(bool permitted, string? conflict, params Invoice[] rows) =>
        InvokeAsync(permitted, conflict, new OrderMarks(true), rows);

    private static Task<InvoiceBatchItemOutcome> InvokeAsync(
        bool permitted, string? conflict, OrderMarks orders, params Invoice[] rows) =>
        InvokeAsync(permitted, new ConflictingDispatcher(conflict ?? "unused"), orders, rows);

    /// <summary>La emisión corre y contesta con esas filas.</summary>
    private static Task<InvoiceBatchItemOutcome> IssueAsync(bool orderMarkFailed, params Invoice[] rows) =>
        InvokeAsync(
            permitted: true,
            new IssuedDispatcher(
                [.. rows.Select(row => InvoiceDto.From(
                    row, new InvoiceDtoReader([], new InvoicingStoredCodes([])), Now,
                    orderMarkFailed && row.Kind == InvoiceKind.Order))]),
            new OrderMarks(!orderMarkFailed),
            rows);

    private static async Task<InvoiceBatchItemOutcome> InvokeAsync(
        bool permitted,
        IRequestDispatcher dispatcher,
        OrderMarks orders,
        Invoice[] rows,
        string grantedPermission = "invoicing.invoice.issue")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<DelegatedExecutionScope>();
        services.AddSingleton(dispatcher);
        services.AddSingleton<IInvoiceRepository>(new Invoices(rows));
        services.AddSingleton<IInvoicingOrders>(orders);
        services.AddSingleton<IClock>(new FixedClock());
        await using var provider = services.BuildServiceProvider();
        var invoker = ActivatorUtilities.CreateInstance<InvoicingBatchItemInvoker>(provider, new Permissions(permitted, grantedPermission));

        return await invoker.InvokeAsync(TenantId, Guid.CreateVersion7(), OrderId, null, TestContext.Current.CancellationToken);
    }

    /// <param name="marked">Lo que contesta la lectura de la marca; <c>null</c> falla.</param>
    private sealed class OrderMarks(bool? marked) : IInvoicingOrders
    {
        public List<(Guid TenantId, Guid OrderId, string Number)> Reads { get; } = [];

        public Task<bool> IsMarkedInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken)
        {
            Reads.Add((tenantId, orderId, number));
            return marked is { } value
                ? Task.FromResult(value)
                : Task.FromException<bool>(new InvalidOperationException("The order cannot be read."));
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

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Permissions(bool permitted, string grantedPermission) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(Guid subjectId, Guid tenantId, string permission, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyCollection<string>?> ResolvePermissionsAsync(Guid subjectId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>?>(permitted ? [grantedPermission] : []);
    }

    private sealed class ConflictingDispatcher(string code) : IRequestDispatcher
    {
        public Task<TResponse> SendAsync<TResponse>(ICommand<TResponse> command, CancellationToken cancellationToken = default) =>
            Task.FromException<TResponse>(new ResourceConflictException(code, "The connection cannot be used."));

        public Task<TResponse> QueryAsync<TResponse>(IQuery<TResponse> query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RefusingDispatcher(string code) : IRequestDispatcher
    {
        public Task<TResponse> SendAsync<TResponse>(ICommand<TResponse> command, CancellationToken cancellationToken = default) =>
            Task.FromException<TResponse>(new InvoicingDomainException(code, "The company has no invoicing provider."));

        public Task<TResponse> QueryAsync<TResponse>(IQuery<TResponse> query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class IssuedDispatcher(IReadOnlyList<InvoiceDto> rows) : IRequestDispatcher
    {
        public Task<TResponse> SendAsync<TResponse>(ICommand<TResponse> command, CancellationToken cancellationToken = default) =>
            Task.FromResult((TResponse)rows);

        public Task<TResponse> QueryAsync<TResponse>(IQuery<TResponse> query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Invoices(Invoice[] rows) : IInvoiceRepository
    {
        public Task<IReadOnlyList<Invoice>> ListByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Invoice>>([.. rows.Where(row => row.TenantId == tenantId && row.OrderId == orderId)]);

        public Task<IReadOnlyList<Invoice>> ListFreightAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Invoice>> ListByIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Invoice>> ListOpenByConnectionAsync(
            Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListLiveProjectChargeIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListAnnulledProjectChargeNumbersAsync(
            Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Invoice>> ListByProjectChargeAsync(
            Guid tenantId, Guid projectChargeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Add(Invoice invoice) => throw new NotSupportedException();
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }
}
