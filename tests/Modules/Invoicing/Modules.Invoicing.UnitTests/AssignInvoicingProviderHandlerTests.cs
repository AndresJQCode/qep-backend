using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

// Spec 2026-12-15 §2 (flujo del PUT) y §6, tarea 2.1: las reglas de «asignar el proveedor de facturación de una empresa», con los
// bordes del módulo en dobles. CA-4: con facturas en envío o por confirmar no cambia nada y la respuesta lleva la lista.
public sealed class AssignInvoicingProviderHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly Guid _tenant = Guid.CreateVersion7();
    private readonly Guid _company = Guid.CreateVersion7();
    private readonly Guid _connectionA = Guid.CreateVersion7();
    private readonly Guid _connectionB = Guid.CreateVersion7();
    private readonly EventLog _log = new();
    private readonly FakeCompanyDirectory _companies = new();
    private readonly FakeAssignmentRepository _repository = new();
    private readonly FakeInvoiceRepository _invoices = new();
    private readonly FakeInvoicingOrders _orders = new();
    private readonly FakeUnitOfWork _unitOfWork;
    private readonly FakeAuditPublisher _audit;
    private readonly FakeProvider _provider;
    private readonly FakeExecutionContext _context;

    public AssignInvoicingProviderHandlerTests()
    {
        _unitOfWork = new FakeUnitOfWork(_log);
        _audit = new FakeAuditPublisher(_log);
        _provider = new FakeProvider("siigo", "Siigo", _log)
            .WithConnection(_connectionA, "Siigo principal", "Taxes", "Sellers")
            .WithConnection(_connectionB, "Siigo norte");
        _context = new FakeExecutionContext(_tenant, InvoicingPermissions.SettingsManage);
        _companies.With(_company, "Café La Montaña SAS", "900123456");
    }

    private AssignInvoicingProviderHandler Handler(FakeExecutionContext? context = null)
    {
        FakeProvider[] providers = [_provider];
        var writer = new AssignmentWriter(providers, _repository, _unitOfWork, _audit, new FakeClock(Now), _invoices, _orders, new FakeInvoicingProjectChargeLabels());
        return new AssignInvoicingProviderHandler(
            context ?? _context,
            FakeModules.AllEnabled(),
            _companies,
            _repository,
            providers,
            writer,
            new AssignInvoicingProviderValidator());
    }

    // Una factura abierta: Pending (saliendo) o, ya vencida la ventana segura del proveedor, Unknown (por confirmar).
    private Invoice OpenInvoice(Guid orderId, Guid connectionId, bool unknown, int createdMinutesAgo)
    {
        var created = Now.AddMinutes(-createdMinutesAgo);
        var invoice = Invoice.PendingFor(
            Guid.CreateVersion7(), _tenant, "siigo", connectionId, orderId, InvoiceKind.Order, "{}", 1, Guid.CreateVersion7(), created,
            InvoiceFixtures.Timings);
        if (unknown)
        {
            Assert.True(invoice.ExpireIfStale(created.Add(InvoiceFixtures.Timings.SafeResendWindow).AddMinutes(1)));
        }

        return invoice;
    }

    private Invoice CreatedInvoice(Guid orderId, Guid connectionId)
    {
        var invoice = OpenInvoice(orderId, connectionId, unknown: false, createdMinutesAgo: 30);
        invoice.MarkCreated("id-1", "FV-1-1", 100m, null, Now);
        return invoice;
    }

    private CompanyInvoicingProvider RowWith(Guid companyId, Guid? connectionId, int bumps = 1)
    {
        var row = CompanyInvoicingProvider.Create(_tenant, companyId, Now);
        if (connectionId is { } connection)
        {
            row.Assign("siigo", connection, Now);
            for (var extra = 1; extra < bumps; extra++)
            {
                row.Assign("siigo", connection, Now);
            }
        }

        _repository.Rows.Add(row);
        return row;
    }

    private Task<InvoicingCompanyDto> AssignAsync(Guid? connectionId, long expectedVersion, Guid? tenantId = null) =>
        Handler().HandleAsync(
            new AssignInvoicingProviderCommand(tenantId ?? _tenant, _company, connectionId, expectedVersion),
            CancellationToken.None);

    [Fact]
    public async Task AnotherTenantIsDeniedBeforeTouchingTheRepository()
    {
        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => AssignAsync(_connectionA, 0, Guid.CreateVersion7()));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(0, _repository.Calls);
        Assert.Equal(0, _companies.Calls);
        Assert.Empty(_log.Events);
    }

    [Fact]
    public async Task WithoutThePermissionTheCallerIsDenied()
    {
        var withoutPermission = new FakeExecutionContext(_tenant);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler(withoutPermission).HandleAsync(
            new AssignInvoicingProviderCommand(_tenant, _company, _connectionA, 0), CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(0, _repository.Calls);
    }

    [Fact]
    public async Task ACompanyOutsideTheTenantIsForbidden()
    {
        var elsewhere = Guid.CreateVersion7();

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler().HandleAsync(
            new AssignInvoicingProviderCommand(_tenant, elsewhere, _connectionA, 0), CancellationToken.None));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(_log.Events);
    }

    [Fact]
    public async Task AStaleVersionIs412()
    {
        RowWith(_company, _connectionA, bumps: 2);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => AssignAsync(_connectionB, 0));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Empty(_log.Events);
    }

    [Fact]
    public async Task AConnectionNoProviderListsIsConnectionInvalidOnConnectionId()
    {
        var error = await Assert.ThrowsAsync<InvoicingDomainException>(() => AssignAsync(Guid.CreateVersion7(), 0));

        Assert.Equal("invoicing.assignment.connection_invalid", error.Code);
        Assert.Contains("ConnectionId", error.FieldErrors.Keys);
        Assert.Empty(_log.Events);
    }

    [Fact]
    public async Task AnInactiveCompanyCannotGetAProvider()
    {
        _companies.With(_company, "Café La Montaña SAS", "900123456", isActive: false);

        var error = await Assert.ThrowsAsync<InvoicingDomainException>(() => AssignAsync(_connectionA, 0));

        Assert.Equal("invoicing.assignment.company_invalid", error.Code);
        Assert.Contains("CompanyId", error.FieldErrors.Keys);
        Assert.Empty(_log.Events);
    }

    [Fact]
    public async Task AnInactiveCompanyCanStillLoseItsProvider()
    {
        _companies.With(_company, "Café La Montaña SAS", "900123456", isActive: false);
        RowWith(_company, _connectionA);

        var dto = await AssignAsync(null, 1);

        Assert.Equal(nameof(InvoicingStatus.NotInvoicing), dto.Status);
        Assert.Null(dto.Provider);
        Assert.Null(dto.Connection);
        Assert.Equal(2L, dto.Version);
    }

    [Fact]
    public async Task AConnectionOfAnotherCompanyIsConnectionTaken()
    {
        var other = Guid.CreateVersion7();
        _companies.With(other, "Distribuidora Norte SAS", "901222333");
        RowWith(other, _connectionB);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => AssignAsync(_connectionB, 0));

        Assert.Equal("invoicing.assignment.connection_taken", error.Code);
        Assert.Empty(_log.Events);
    }

    [Fact]
    public async Task OpenInvoicesOnTheReleasedConnectionAre409WithTheListAndNothingIsSaved()
    {
        var firstOrder = Guid.CreateVersion7();
        var secondOrder = Guid.CreateVersion7();
        RowWith(_company, _connectionA);
        _orders.Labels[firstOrder] = new InvoicingOrderLabel("PED-1001", "Cliente uno");
        _orders.Labels[secondOrder] = new InvoicingOrderLabel("PED-1002", "Cliente dos");
        _invoices.Add(OpenInvoice(firstOrder, _connectionA, unknown: false, createdMinutesAgo: 20));
        _invoices.Add(OpenInvoice(secondOrder, _connectionA, unknown: true, createdMinutesAgo: 10));
        // Una abierta de otra conexión y una ya creada de ésta no frenan nada.
        _invoices.Add(OpenInvoice(Guid.CreateVersion7(), _connectionB, unknown: false, createdMinutesAgo: 5));
        _invoices.Add(CreatedInvoice(Guid.CreateVersion7(), _connectionA));

        var error = await Assert.ThrowsAsync<InvoicingOpenInvoicesException>(() => AssignAsync(_connectionB, 1));

        Assert.Equal("invoicing.assignment.open_invoices", error.Code);
        Assert.Equal(2, error.OpenInvoices.Count);
        Assert.Equal(new InvoicingOpenInvoice(firstOrder, "PED-1001", InvoicingOpenInvoiceStatus.Sending), error.OpenInvoices[0]);
        Assert.Equal(new InvoicingOpenInvoice(secondOrder, "PED-1002", InvoicingOpenInvoiceStatus.ToConfirm), error.OpenInvoices[1]);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Equal(0, _unitOfWork.Transactions);
        Assert.Empty(_provider.Applied);
        Assert.Empty(_audit.Published);
    }

    [Fact]
    public async Task RemovingTheProviderAlsoChecksOpenInvoices()
    {
        var order = Guid.CreateVersion7();
        var row = RowWith(_company, _connectionA);
        _invoices.Add(OpenInvoice(order, _connectionA, unknown: true, createdMinutesAgo: 10));

        var error = await Assert.ThrowsAsync<InvoicingOpenInvoicesException>(() => AssignAsync(null, 1));

        Assert.Single(error.OpenInvoices);
        Assert.Equal(_connectionA, row.ConnectionId);
        Assert.Equal(1L, row.Version);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task TheSameConnectionAgainWritesNothing()
    {
        RowWith(_company, _connectionA);

        var dto = await AssignAsync(_connectionA, 1);

        Assert.Equal(1L, dto.Version);
        Assert.Equal(_connectionA, dto.Connection?.Id);
        Assert.Empty(_log.Events);
        Assert.Empty(_provider.Applied);
        Assert.Empty(_audit.Published);
    }

    [Fact]
    public async Task NoProviderOnACompanyWithoutProviderWritesNothing()
    {
        var dto = await AssignAsync(null, 0);

        Assert.Equal(0L, dto.Version);
        Assert.Equal(nameof(InvoicingStatus.NotInvoicing), dto.Status);
        Assert.Empty(_log.Events);
        Assert.Empty(_repository.Added);
    }

    [Fact]
    public async Task AssigningCallsTheProviderInsideTheTransactionAndAudits()
    {
        RowWith(_company, _connectionA);

        var dto = await AssignAsync(_connectionB, 1);

        Assert.Equal(2L, dto.Version);
        Assert.Equal(new InvoicingProviderRefDto("siigo", "Siigo"), dto.Provider);
        Assert.Equal(new InvoicingConnectionDto(_connectionB, "Siigo norte"), dto.Connection);
        Assert.Equal(nameof(InvoicingStatus.Ready), dto.Status);
        Assert.Empty(dto.MissingSteps);

        var change = Assert.Single(_provider.Applied);
        Assert.Equal(_tenant, change.TenantId);
        Assert.Equal(_company, change.CompanyId);
        Assert.Equal(_connectionA, change.ReleasedConnectionId);
        Assert.Equal(_connectionB, change.AssignedConnectionId);

        // El proveedor se entera dentro de la transacción: después de guardar y antes de confirmar.
        Assert.True(_log.Events.IndexOf("begin") < _log.Events.IndexOf("save"));
        Assert.True(_log.Events.IndexOf("save") < _log.Events.IndexOf("apply"));
        Assert.True(_log.Events.IndexOf("apply") < _log.Events.IndexOf("commit"));
        Assert.Equal(1, _log.Events.Count(entry => entry == "commit"));

        var audit = Assert.Single(_audit.Published);
        Assert.Equal(_tenant, audit.TenantId);
        Assert.Equal(_context.SubjectId, audit.ActorId);
        Assert.Equal("invoicing.assignment.changed", audit.Action);
        Assert.Equal("company", audit.ResourceType);
        Assert.Equal(_company.ToString(), audit.ResourceId);
    }

    [Fact]
    public async Task AssigningToACompanyWithoutRowCreatesItAtVersionOne()
    {
        var dto = await AssignAsync(_connectionA, 0);

        var row = Assert.Single(_repository.Added);
        Assert.Equal(_company, row.CompanyId);
        Assert.Equal("siigo", row.ProviderKey);
        Assert.Equal(_connectionA, row.ConnectionId);
        Assert.Equal(1L, dto.Version);
        Assert.Equal(nameof(InvoicingStatus.Incomplete), dto.Status);
        Assert.Equal(["Taxes", "Sellers"], dto.MissingSteps);
        var change = Assert.Single(_provider.Applied);
        Assert.Null(change.ReleasedConnectionId);
        Assert.Equal(_connectionA, change.AssignedConnectionId);
    }

    [Fact]
    public async Task RemovingTheProviderKeepsTheRowWithNullsAndBumpsTheVersion()
    {
        var row = RowWith(_company, _connectionA);

        var dto = await AssignAsync(null, 1);

        Assert.Equal(2L, dto.Version);
        Assert.Null(row.ConnectionId);
        Assert.Null(row.ProviderKey);
        Assert.Empty(_repository.Added);
        Assert.Equal([], dto.MissingSteps);
        var change = Assert.Single(_provider.Applied);
        Assert.Equal(_connectionA, change.ReleasedConnectionId);
        Assert.Null(change.AssignedConnectionId);
    }
}
