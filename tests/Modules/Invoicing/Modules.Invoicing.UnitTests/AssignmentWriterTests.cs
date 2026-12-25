using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

// Spec 2026-12-15 §2: el único escritor de la asignación de una empresa. Aquí, lo que hace con varios pasos a la vez y con las facturas
// abiertas de lo que se suelta; las reglas del PUT están en AssignInvoicingProviderHandlerTests.
public sealed class AssignmentWriterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly Guid _tenant = Guid.CreateVersion7();
    private readonly Guid _actor = Guid.CreateVersion7();
    private readonly Guid _companyX = Guid.CreateVersion7();
    private readonly Guid _companyY = Guid.CreateVersion7();
    private readonly Guid _connectionA = Guid.CreateVersion7();
    private readonly Guid _connectionB = Guid.CreateVersion7();
    private readonly EventLog _log = new();
    private readonly FakeAssignmentRepository _repository = new();
    private readonly FakeUnitOfWork _unitOfWork;
    private readonly FakeAuditPublisher _audit;
    private readonly FakeProvider _provider;
    private readonly FakeInvoiceRepository _invoices = new();
    private readonly FakeInvoicingOrders _orders = new();
    private readonly FakeInvoicingProjectChargeLabels _projectCharges = new();
    private readonly AssignmentWriter _writer;

    public AssignmentWriterTests()
    {
        _unitOfWork = new FakeUnitOfWork(_log);
        _audit = new FakeAuditPublisher(_log);
        _provider = new FakeProvider("siigo", "Siigo", _log)
            .WithConnection(_connectionA, "Siigo principal")
            .WithConnection(_connectionB, "Siigo norte");
        FakeProvider[] providers = [_provider];
        _writer = new AssignmentWriter(providers, _repository, _unitOfWork, _audit, new FakeClock(Now), _invoices, _orders, _projectCharges);
    }

    private CompanyInvoicingProvider RowWith(Guid companyId, Guid connectionId, string providerKey = "siigo")
    {
        var row = CompanyInvoicingProvider.Create(_tenant, companyId, Now);
        row.Assign(providerKey, connectionId, Now);
        _repository.Rows.Add(row);
        return row;
    }

    // La conexión pasa a otra empresa: la anterior queda sin proveedor y la nueva la recibe.
    private Task<IReadOnlyList<CompanyInvoicingProvider>> MoveAsync(CompanyInvoicingProvider previous, Guid companyId) =>
        _writer.ApplyAsync(
            _tenant,
            _actor,
            [
                new AssignmentStep(previous.CompanyId, previous, null, null),
                new AssignmentStep(companyId, null, "siigo", _connectionA),
            ],
            CancellationToken.None);

    [Fact]
    public async Task MovingAConnectionClearsItsPreviousCompany()
    {
        var previous = RowWith(_companyX, _connectionA);

        await MoveAsync(previous, _companyY);

        Assert.Null(previous.ConnectionId);
        Assert.Null(previous.ProviderKey);
        Assert.Equal(2L, previous.Version);
        var target = Assert.Single(_repository.Added);
        Assert.Equal(_companyY, target.CompanyId);
        Assert.Equal("siigo", target.ProviderKey);
        Assert.Equal(_connectionA, target.ConnectionId);
        // Una sola transacción para las dos empresas, y el proveedor se entera de las dos escrituras antes de confirmar.
        Assert.Equal(1, _unitOfWork.Transactions);
        Assert.Equal(1, _log.Events.Count(entry => entry == "commit"));
        Assert.Equal(2, _provider.Applied.Count);
        Assert.All(_provider.Applied, change => Assert.True(_log.Events.IndexOf("commit") > _log.Events.LastIndexOf("apply")));
        Assert.Equal(2, _audit.Published.Count);
    }

    [Fact]
    public async Task AConnectionWithoutCompanyIsJustAssigned()
    {
        await _writer.ApplyAsync(
            _tenant, _actor, [new AssignmentStep(_companyY, null, "siigo", _connectionA)], CancellationToken.None);

        var target = Assert.Single(_repository.Added);
        Assert.Equal(_connectionA, target.ConnectionId);
        var change = Assert.Single(_provider.Applied);
        Assert.Null(change.ReleasedConnectionId);
        Assert.Equal(_connectionA, change.AssignedConnectionId);
    }

    [Fact]
    public async Task ReleasingAConnectionOfAnUnregisteredProviderOnlyReachesTheRegisteredOne()
    {
        var previous = RowWith(_companyX, _connectionA);
        var target = RowWith(_companyY, Guid.CreateVersion7(), "retirado");

        await _writer.ApplyAsync(
            _tenant,
            _actor,
            [
                new AssignmentStep(_companyX, previous, null, null),
                new AssignmentStep(_companyY, target, "siigo", _connectionA),
            ],
            CancellationToken.None);

        Assert.Null(previous.ConnectionId);
        Assert.Equal("siigo", target.ProviderKey);
        Assert.Equal(_connectionA, target.ConnectionId);
        Assert.Contains("commit", _log.Events);
        Assert.Equal(
            [(_companyX, (Guid?)_connectionA, (Guid?)null), (_companyY, null, _connectionA)],
            _provider.Applied.Select(change => (change.CompanyId, change.ReleasedConnectionId, change.AssignedConnectionId)));
    }

    [Fact]
    public async Task OpenInvoicesOnTheMovedConnectionAre409()
    {
        var previous = RowWith(_companyX, _connectionA);
        _invoices.Add(Invoice.PendingFor(
            Guid.CreateVersion7(), _tenant, "siigo", _connectionA, Guid.CreateVersion7(), InvoiceKind.Order, "{}", 1, Guid.CreateVersion7(), Now,
            InvoiceFixtures.Timings));

        var error = await Assert.ThrowsAsync<InvoicingOpenInvoicesException>(() => MoveAsync(previous, _companyY));

        Assert.Equal("invoicing.assignment.open_invoices", error.Code);
        Assert.Equal(_connectionA, previous.ConnectionId);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_repository.Added);
        Assert.Empty(_provider.Applied);
    }

    [Fact]
    public async Task OpenInvoicesMapPendingToSendingAndUnknownToToConfirm()
    {
        var previous = RowWith(_companyX, _connectionA);
        var sendingOrder = Guid.CreateVersion7();
        var unknownOrder = Guid.CreateVersion7();
        var both = Guid.CreateVersion7();
        _invoices.Add(Open(sendingOrder, Now.AddMinutes(-1)));
        _invoices.Add(Unknown(unknownOrder));
        _invoices.Add(Unknown(both));
        _invoices.Add(Open(both, Now));
        _orders.Labels[sendingOrder] = new("PED-1001", "Café La Montaña");
        _orders.Labels[unknownOrder] = new("PED-1002", null);

        var error = await Assert.ThrowsAsync<InvoicingOpenInvoicesException>(() => MoveAsync(previous, _companyY));

        Assert.Equal(
            [
                new InvoicingOpenInvoice(sendingOrder, "PED-1001", InvoicingOpenInvoiceStatus.Sending),
                new InvoicingOpenInvoice(unknownOrder, "PED-1002", InvoicingOpenInvoiceStatus.ToConfirm),
                // Un pedido con una fila por confirmar y otra saliendo cuenta una vez, por confirmar; sin etiqueta, el número es nulo.
                new InvoicingOpenInvoice(both, null, InvoicingOpenInvoiceStatus.ToConfirm),
            ],
            error.OpenInvoices.OrderBy(invoice => invoice.OrderNumber is null).ThenBy(invoice => invoice.OrderNumber));
    }

    private Invoice OpenOfAProjectCharge(Guid chargeId, DateTimeOffset createdAt) =>
        Invoice.PendingForProjectCharge(
            Guid.CreateVersion7(), _tenant, "siigo", _connectionA, chargeId, "{}", 1, Guid.CreateVersion7(), createdAt,
            InvoiceFixtures.Timings);

    [Fact]
    public async Task AnOpenProjectChargeInvoiceStopsTheMoveWithoutAnOrder()
    {
        var previous = RowWith(_companyX, _connectionA);
        var charge = Guid.CreateVersion7();
        _invoices.Add(OpenOfAProjectCharge(charge, Now));

        var error = await Assert.ThrowsAsync<InvoicingOpenInvoicesException>(() => MoveAsync(previous, _companyY));

        // Un cobro que no se encuentra conserva su id y no revela proyecto.
        Assert.Equal(
            [new InvoicingOpenInvoice(null, null, InvoicingOpenInvoiceStatus.Sending, ProjectChargeId: charge)], error.OpenInvoices);
        Assert.Equal(_connectionA, previous.ConnectionId);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task EachProjectChargeInvoiceCountsOnItsOwnNextToTheOrders()
    {
        var previous = RowWith(_companyX, _connectionA);
        var order = Guid.CreateVersion7();
        var sendingId = Guid.CreateVersion7();
        var unknownId = Guid.CreateVersion7();
        var sendingProject = Guid.CreateVersion7();
        var unknownProject = Guid.CreateVersion7();
        var unknownCharge = OpenOfAProjectCharge(unknownId, Now.AddHours(-25));
        Assert.True(unknownCharge.ExpireIfStale(Now));
        _invoices.Add(Open(order, Now));
        _invoices.Add(OpenOfAProjectCharge(sendingId, Now));
        _invoices.Add(unknownCharge);
        _orders.Labels[order] = new("PED-1001", "Café La Montaña");
        _projectCharges.Labels[sendingId] = new(sendingProject, "Portal de clientes");
        _projectCharges.Labels[unknownId] = new(unknownProject, "Tienda en línea");

        var error = await Assert.ThrowsAsync<InvoicingOpenInvoicesException>(() => MoveAsync(previous, _companyY));

        Assert.Equal(
            [
                new InvoicingOpenInvoice(order, "PED-1001", InvoicingOpenInvoiceStatus.Sending),
                new InvoicingOpenInvoice(
                    null, null, InvoicingOpenInvoiceStatus.Sending, sendingProject, sendingId, "Portal de clientes"),
                new InvoicingOpenInvoice(
                    null, null, InvoicingOpenInvoiceStatus.ToConfirm, unknownProject, unknownId, "Tienda en línea"),
            ],
            error.OpenInvoices.OrderBy(invoice => invoice.OrderId is null).ThenBy(invoice => invoice.Status));
    }

    private Invoice Open(Guid orderId, DateTimeOffset createdAt) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), _tenant, "siigo", _connectionA, orderId, InvoiceKind.Order, "{}", 1, Guid.CreateVersion7(), createdAt,
            InvoiceFixtures.Timings);

    private Invoice Unknown(Guid orderId)
    {
        var invoice = Open(orderId, Now.AddHours(-25));
        Assert.True(invoice.ExpireIfStale(Now));
        return invoice;
    }

    // Tarjeta 516: la comprobación barata de antes de la transacción no basta; una factura que una emisión confirmó mientras el cambio
    // esperaba el candado de la asignación lo detiene igual.
    [Fact]
    public async Task AnInvoiceOpenedAfterTheFirstCheckStillStopsTheChange()
    {
        var previous = RowWith(_companyX, _connectionA);
        _unitOfWork.WhileWaitingForTheAssignmentLock = () => _invoices.Add(Invoice.PendingFor(
            Guid.CreateVersion7(), _tenant, "siigo", _connectionA, Guid.CreateVersion7(), InvoiceKind.Order, "{}", 1, Guid.CreateVersion7(), Now,
            InvoiceFixtures.Timings));

        var error = await Assert.ThrowsAsync<InvoicingOpenInvoicesException>(() => MoveAsync(previous, _companyY));

        Assert.Equal("invoicing.assignment.open_invoices", error.Code);
        Assert.Equal(_connectionA, previous.ConnectionId);
        Assert.DoesNotContain("commit", _log.Events);
        Assert.Empty(_provider.Applied);
    }
}
