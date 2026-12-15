using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.UnitTests;

// Dobles de los puertos de Invoicing: los bordes del módulo (proveedor, empresas, base, auditoría, reloj). La asignación, el escritor y
// los casos de uso son los reales. Las pruebas leen lo que el módulo dejó en ellos.

/// <summary>El orden en que el módulo habló con sus bordes: la base («begin», «save», «commit»), el proveedor («apply») y la auditoría.</summary>
internal sealed class EventLog
{
    public List<string> Events { get; } = [];
}

internal sealed class FakeExecutionContext(Guid tenantId, params string[] permissions) : IExecutionContext
{
    public Guid SubjectId { get; } = Guid.CreateVersion7();

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => permissions.Contains(permission);
}

internal sealed class FakeModules(TenantModuleSet? set) : ITenantModules
{
    public static FakeModules AllEnabled() => new(TenantModuleSet.FromStored(TenantModuleKeys.All));

    public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(set);
}

internal sealed class FakeClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; } = now;
}

internal sealed class FakeCompanyDirectory : IInvoicingCompanyDirectory
{
    private readonly Dictionary<Guid, InvoicingCompanyRef> _companies = [];

    public int Calls { get; private set; }

    public FakeCompanyDirectory With(Guid id, string name, string taxId, bool isActive = true)
    {
        _companies[id] = new InvoicingCompanyRef(id, name, taxId, isActive);
        return this;
    }

    public Task<IReadOnlyList<InvoicingCompanyRef>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<IReadOnlyList<InvoicingCompanyRef>>([.. _companies.Values]);
    }

    public Task<InvoicingCompanyRef?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(_companies.GetValueOrDefault(companyId));
    }
}

internal sealed class FakeAssignmentRepository : ICompanyInvoicingProviderRepository
{
    public List<CompanyInvoicingProvider> Rows { get; } = [];

    public int Calls { get; private set; }

    public List<CompanyInvoicingProvider> Added { get; } = [];

    public Task<IReadOnlyList<CompanyInvoicingProvider>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<IReadOnlyList<CompanyInvoicingProvider>>([.. Rows]);
    }

    public Task<CompanyInvoicingProvider?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(Rows.Find(row => row.CompanyId == companyId));
    }

    public Task<CompanyInvoicingProvider?> FindByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(Rows.Find(row => row.ConnectionId == connectionId));
    }

    public void Add(CompanyInvoicingProvider row)
    {
        Added.Add(row);
        Rows.Add(row);
    }
}

internal sealed class FakeUnitOfWork(EventLog log) : IInvoicingUnitOfWork
{
    public int Saves { get; private set; }

    public int Transactions { get; private set; }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        log.Events.Add("save");
        return Task.CompletedTask;
    }

    public Task<IInvoicingTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        Transactions++;
        log.Events.Add("begin");
        return Task.FromResult<IInvoicingTransaction>(new Transaction(log));
    }

    private sealed class Transaction(EventLog log) : IInvoicingTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            log.Events.Add("commit");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class FakeAuditPublisher(EventLog log) : IInvoicingAuditPublisher
{
    public List<(Guid TenantId, Guid ActorId, string Action, string ResourceType, string ResourceId)> Published { get; } = [];

    public void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt)
    {
        log.Events.Add("audit");
        Published.Add((tenantId, actorId, action, resourceType, resourceId));
    }
}

/// <summary>Un proveedor de facturación de mentira: sus conexiones, las facturas abiertas de cada una y los pasos que le faltan.</summary>
internal sealed class FakeProvider(string key, string name, EventLog log) : IInvoicingProvider
{
    public string Key { get; } = key;

    public string Name { get; } = name;

    public List<InvoicingConnectionRef> Connections { get; } = [];

    public Dictionary<Guid, IReadOnlyList<InvoicingOpenInvoice>> OpenInvoices { get; } = [];

    public Dictionary<Guid, IReadOnlyList<string>> MissingSteps { get; } = [];

    public List<InvoicingAssignmentChange> Applied { get; } = [];

    public FakeProvider WithConnection(Guid id, string connectionName, params string[] missingSteps)
    {
        Connections.Add(new InvoicingConnectionRef(id, connectionName));
        MissingSteps[id] = missingSteps;
        return this;
    }

    public Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InvoicingConnectionRef>>([.. Connections]);

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>(
            connectionIds.ToDictionary(id => id, id => MissingSteps.GetValueOrDefault(id) ?? []));

    public Task<IReadOnlyList<InvoicingOpenInvoice>> ListOpenInvoicesAsync(
        Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        Task.FromResult(OpenInvoices.GetValueOrDefault(connectionId) ?? []);

    public Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken)
    {
        Applied.Add(change);
        log.Events.Add("apply");
        return Task.CompletedTask;
    }

    // Las pruebas de asignación no emiten facturas: lo de emitir lo programa el proveedor de las pruebas de emisión.
    public InvoiceTimings Timings => InvoiceFixtures.Timings;

    public Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
