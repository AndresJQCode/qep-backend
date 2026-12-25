using BuildingBlocks.Application;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.UnitTests;

// Los bordes de los casos de uso de facturas y tandas: el proveedor, los pedidos, las tandas y la base. El repositorio de facturas es el de
// InvoicingTestDoubles.

/// <summary>Sin registro de módulos: el tenant tiene todo efectivo.</summary>
internal sealed class NoModuleRegistry : ITenantModules
{
    public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult<TenantModuleSet?>(null);
}

/// <summary>El contexto de quien opera las facturas.</summary>
internal sealed class IssuerContext(Guid tenantId, bool canIssue = true) : IExecutionContext
{
    public Guid SubjectId { get; } = Guid.CreateVersion7();

    public TenantId TenantId { get; } = new(tenantId);

    public bool HasPermission(string permission) => canIssue && permission == InvoicingPermissions.InvoiceIssue;
}

/// <summary>Un proveedor de facturación que sólo programa lo que la prueba pide: lo demás no se llama.</summary>
internal sealed class ScriptedProvider(string key = InvoiceFixtures.Provider) : IInvoicingProvider
{
    public string Key { get; } = key;

    public string Name { get; init; } = key;

    public InvoicingCallFailureProfile CallFailures { get; } = new(["Send"], [new("X-Test-Key", "<TEST_KEY>")]);

    public InvoiceTimings Timings { get; init; } = InvoiceFixtures.Timings;

    public Func<InvoiceProviderRef, InvoiceStampResult>? Stamp { get; set; }

    public Func<InvoiceProviderRef, InvoicePdf>? Pdf { get; set; }

    public Func<string, InvoicePreparationRefusal?>? Refusal { get; set; }

    public Action? Usable { get; set; }

    public Func<InvoicePreparationRequest, InvoicePreparation>? Preparation { get; set; }

    public Func<ProjectChargePreparationRequest, InvoicePreparation>? ProjectPreparation { get; set; }

    public List<InvoiceProviderRef> Calls { get; } = [];

    public Func<InvoiceSendRequest, InvoiceSendResult>? Send { get; set; }

    public List<InvoiceSendRequest> Sent { get; } = [];

    public Func<InvoiceProviderRef, InvoiceLookupResult>? Lookup { get; set; }

    public Task<InvoicePreparation> PrepareProjectChargeAsync(
        ProjectChargePreparationRequest request, CancellationToken cancellationToken) => Task.FromResult(ProjectPreparation!(request));

    public Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        Calls.Add(invoice);
        return Task.FromResult(Stamp!(invoice));
    }

    public Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        Calls.Add(invoice);
        return Task.FromResult(Pdf!(invoice));
    }

    public Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        Usable!();
        return Task.CompletedTask;
    }

    public Task<InvoicePreparationRefusal?> RefusalForAsync(
        Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken) =>
        Task.FromResult(Refusal!(currency));

    public Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Preparation!(request));

    public Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken cancellationToken)
    {
        if (Send is null)
        {
            throw new NotSupportedException();
        }

        Sent.Add(request);
        return Task.FromResult(Send(request));
    }

    public Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        if (Lookup is null)
        {
            throw new NotSupportedException();
        }

        Calls.Add(invoice);
        return Task.FromResult(Lookup(invoice));
    }
}

/// <summary>Las tandas: ninguna tiene el pedido, salvo que la prueba diga otra cosa.</summary>
internal sealed class NoBatches : IInvoiceBatchRepository
{
    public Guid? Open { get; init; }

    public Task<Guid?> FindOpenBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Open);

    public void Add(InvoiceBatch batch) => throw new NotSupportedException();

    public Task<InvoiceBatch?> FindAsync(Guid tenantId, Guid batchId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> ListOpenOrderIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<(IReadOnlyList<InvoiceBatch> Items, int Total)> SearchAsync(
        Guid tenantId, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>Los pedidos vistos al leer una factura: el pedido siempre confirma su marca.</summary>
internal sealed class MarkedOrders : IInvoicingOrders
{
    public Task<bool> IsMarkedInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken) => Task.FromResult(true);

    public InvoicingOrderRef? Order { get; init; }

    /// <summary>El pedido no es del tenant: la lectura contesta <c>null</c>.</summary>
    public bool OrderMissing { get; init; }

    /// <summary>La precondición del pedido sin cumplir; <c>null</c> si las cumple.</summary>
    public string? UnmetCode { get; init; }

    public Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        Order is null && !OrderMissing
            ? throw new NotSupportedException()
            : Task.FromResult(Order is null ? null : new InvoicingOrderState(Order, UnmetCode));

    public Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        Order is null && !OrderMissing ? throw new NotSupportedException() : Task.FromResult(Order);

    public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task MarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> UnmarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) => throw new NotSupportedException();
}
