using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>El único sitio que lee lo que un proyecto exige para facturar (tarjeta 664): los ajustes y las órdenes de compra del cliente. Lo usan
/// el camino de facturar y el composer, que ofrece <c>Invoice</c>. Ninguno de los dos arma un <see cref="ProjectInvoiceGate"/> por su cuenta.</summary>
public sealed class ProjectInvoiceGateReader(IProjectBillingSettingsRepository settings, IClientPurchaseOrderRepository orders)
{
    internal async Task<ProjectInvoiceGate> ReadAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        (await ReadWithOrdersAsync(tenantId, projectId, cancellationToken)).Gate;

    /// <summary>El gate y las órdenes con las que se armó, para que quien además las dibuja no las lea dos veces.</summary>
    internal async Task<(ProjectInvoiceGate Gate, IReadOnlyList<ClientPurchaseOrder> Orders)> ReadWithOrdersAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var stored = await settings.FindAsync(tenantId, projectId, cancellationToken);
        var all = await orders.ListByProjectAsync(tenantId, projectId, cancellationToken);
        var gate = new ProjectInvoiceGate(
            stored?.PreInvoiceEnabled ?? false,
            stored?.PurchaseOrderRequired ?? false,
            all.Where(order => order.IsInForce).Select(order => order.Id).ToHashSet(),
            new HashSet<Guid>());
        return (gate, all);
    }
}
