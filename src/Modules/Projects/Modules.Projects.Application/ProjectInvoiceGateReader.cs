using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>El único sitio que lee lo que un proyecto exige para facturar (tarjeta 664): los ajustes, las órdenes de compra del cliente y, de los
/// cobros que le importan a quien pregunta, cuáles tienen una factura electrónica vigente (tarjeta 677). Lo usan
/// el camino de facturar y el composer, que ofrece <c>Invoice</c>. Ninguno de los dos arma un <see cref="ProjectInvoiceGate"/> por su cuenta.</summary>
public sealed class ProjectInvoiceGateReader(
    IProjectBillingSettingsRepository settings,
    IClientPurchaseOrderRepository orders,
    IProjectChargeElectronicInvoices electronicInvoices)
{
    /// <summary>Los números de las facturas electrónicas anuladas del cobro: lo que el pago mira antes de marcarse (tarjeta 753).</summary>
    internal Task<IReadOnlySet<string>> ListAnnulledNumbersAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
        electronicInvoices.ListAnnulledNumbersAsync(tenantId, chargeId, cancellationToken);

    internal async Task<ProjectInvoiceGate> ReadAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> confirmedChargeIds, CancellationToken cancellationToken) =>
        (await ReadWithOrdersAsync(tenantId, projectId, confirmedChargeIds, cancellationToken)).Gate;

    /// <summary>El gate y las órdenes con las que se armó, para que quien además las dibuja no las lea dos veces.</summary>
    internal async Task<(ProjectInvoiceGate Gate, IReadOnlyList<ClientPurchaseOrder> Orders)> ReadWithOrdersAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> confirmedChargeIds, CancellationToken cancellationToken)
    {
        var stored = await settings.FindAsync(tenantId, projectId, cancellationToken);
        var all = await orders.ListByProjectAsync(tenantId, projectId, cancellationToken);
        var gate = new ProjectInvoiceGate(
            stored?.PreInvoiceEnabled ?? false,
            stored?.PurchaseOrderRequired ?? false,
            all.Where(order => order.IsInForce).Select(order => order.Id).ToHashSet(),
            confirmedChargeIds.Count == 0
                ? new HashSet<Guid>()
                : await electronicInvoices.ListLiveAsync(tenantId, confirmedChargeIds, cancellationToken));
        return (gate, all);
    }
}
