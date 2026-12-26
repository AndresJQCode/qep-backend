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

/// <summary>Las llamadas fallidas en memoria: el filtrado real es de la base; aquí se anota con qué se buscó.</summary>
internal sealed class FakeCallFailureRepository : IInvoicingCallFailureRepository
{
    public List<InvoicingCallFailure> Rows { get; } = [];

    public List<(Guid TenantId, string? ProviderKey, string? Operation, int Page, int PageSize)> Searches { get; } = [];

    public Task<(IReadOnlyList<InvoicingCallFailure> Items, int Total)> SearchAsync(
        Guid tenantId,
        string? providerKey,
        string? operation,
        int? status,
        DateTimeOffset? since,
        DateTimeOffset? until,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        Searches.Add((tenantId, providerKey, operation, page, pageSize));
        return Task.FromResult<(IReadOnlyList<InvoicingCallFailure>, int)>(([.. Rows], Rows.Count));
    }

    public Task<InvoicingCallFailure?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Rows.Find(row => row.TenantId == tenantId && row.Id == id));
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

    public List<Guid> LockedOrders { get; } = [];

    public Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        LockedOrders.Add(orderId);
        log.Events.Add("lock");
        return Task.CompletedTask;
    }

    public Task<IInvoicingTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        Transactions++;
        log.Events.Add("begin");
        return Task.FromResult<IInvoicingTransaction>(new Transaction(log));
    }

    public List<Guid> LockedCharges { get; } = [];

    /// <summary>Lo que otro alcanzó a dejar guardado cuando se concede el candado del Cobro.</summary>
    public Action? OnChargeLock { get; set; }

    public Task LockProjectChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken)
    {
        LockedCharges.Add(chargeId);
        log.Events.Add("lock");
        OnChargeLock?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>Lo que pasó mientras el módulo esperaba el candado de la asignación: una emisión que confirmó su factura, por ejemplo.</summary>
    public Action? WhileWaitingForTheAssignmentLock { get; set; }

    public Task LockAssignmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken)
    {
        log.Events.Add("lock");
        WhileWaitingForTheAssignmentLock?.Invoke();
        return Task.CompletedTask;
    }

    public Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) => Task.CompletedTask;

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

    public List<(Guid TenantId, Guid ActorId, string Action, string ResourceType, string ResourceId, string Details)> Details { get; } = [];

    public void PublishDetails(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string detailsJson,
        DateTimeOffset occurredAt)
    {
        log.Events.Add("audit");
        Details.Add((tenantId, actorId, action, resourceType, resourceId, detailsJson));
    }
}

/// <summary>Las facturas del módulo, en memoria: es el repositorio real el que filtra por tenant en la base; aquí el borde son las filas.</summary>
internal sealed class FakeInvoiceRepository : IInvoiceRepository
{
    public List<Invoice> Rows { get; } = [];

    public Task<IReadOnlyList<Invoice>> ListByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Invoice>>(
            [.. Rows.Where(row => row.TenantId == tenantId && row.OrderId == orderId).OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)]);

    public Task<IReadOnlyList<Invoice>> ListByIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Invoice>>([.. Rows.Where(row => row.TenantId == tenantId && invoiceIds.Contains(row.Id))]);

    public Task<IReadOnlyList<Invoice>> ListFreightAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Invoice>>(
            [.. Rows.Where(row => row.TenantId == tenantId && row.OrderId.HasValue && orderIds.Contains(row.OrderId.Value) && row.Kind == InvoiceKind.Freight)]);

    public Task<IReadOnlyList<Invoice>> ListOpenByConnectionAsync(
        Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Invoice>>(
            [.. Rows.Where(row => row.TenantId == tenantId && row.ConnectionId == connectionId && row.IsOpen)
                .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)]);

    public Task<IReadOnlyList<string>> ListAnnulledProjectChargeNumbersAsync(
        Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(
            [.. Rows.Where(row => row.TenantId == tenantId && row.ProjectChargeId == chargeId
                    && row.Status == InvoiceStatus.Annulled && row.Number != null)
                .Select(row => row.Number!)]);

    public Task<IReadOnlyList<Guid>> ListLiveProjectChargeIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>(
            [.. Rows.Where(row => row.TenantId == tenantId && row.IsLive && row.ProjectChargeId.HasValue
                    && chargeIds.Contains(row.ProjectChargeId.Value))
                .Select(row => row.ProjectChargeId!.Value).Distinct()]);

    public Task<IReadOnlyList<Invoice>> ListByProjectChargeAsync(
        Guid tenantId, Guid projectChargeId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Invoice>>(
            [.. Rows.Where(row => row.TenantId == tenantId && row.ProjectChargeId == projectChargeId)
                .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)]);

    public void Add(Invoice invoice) => Rows.Add(invoice);
}

/// <summary>Los pedidos de Quotations vistos desde Facturación electrónica: el número que muestra <c>/orders</c> de cada uno.</summary>
internal sealed class FakeInvoicingOrders : IInvoicingOrders
{
    public Dictionary<Guid, InvoicingOrderLabel> Labels { get; } = [];

    public Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task MarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> IsMarkedInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> UnmarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, InvoicingOrderLabel>>(
            orderIds.Where(Labels.ContainsKey).ToDictionary(id => id, id => Labels[id]));
}

/// <summary>Los proyectos vistos desde Facturación electrónica: a qué proyecto pertenece cada cobro.</summary>
internal sealed class FakeInvoicingProjectChargeLabels : IInvoicingProjectChargeLabels
{
    public Dictionary<Guid, InvoicingProjectChargeLabel> Labels { get; } = [];

    public Task<IReadOnlyDictionary<Guid, InvoicingProjectChargeLabel>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, InvoicingProjectChargeLabel>>(
            chargeIds.Where(Labels.ContainsKey).ToDictionary(id => id, id => Labels[id]));
}

/// <summary>Un proveedor de facturación de mentira: sus conexiones y los pasos que le faltan.</summary>
internal sealed class FakeProvider(string key, string name, EventLog log) : IInvoicingProvider
{
    public string Key { get; } = key;

    public string Name { get; } = name;

    public InvoicingCallFailureProfile CallFailures { get; init; } = new(["Send"], [new("X-Test-Key", "<TEST_KEY>")]);

    public List<InvoicingConnectionRef> Connections { get; } = [];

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

    public Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken)
    {
        Applied.Add(change);
        log.Events.Add("apply");
        return Task.CompletedTask;
    }

    // Las pruebas de asignación no emiten facturas: lo de emitir lo programa el proveedor de las pruebas de emisión.
    public InvoiceTimings Timings => InvoiceFixtures.Timings;

    public Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<InvoicePreparationRefusal?> RefusalForAsync(
        Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<InvoicePreparation> PrepareProjectChargeAsync(
        ProjectChargePreparationRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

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
