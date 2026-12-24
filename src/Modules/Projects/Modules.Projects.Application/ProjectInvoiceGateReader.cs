using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>El único sitio que lee lo que un proyecto exige para facturar (tarjeta 664): lo usan el camino de facturar y el composer, que
/// ofrece <c>Invoice</c>. Ninguno de los dos arma un <see cref="ProjectInvoiceGate"/> por su cuenta.</summary>
public sealed class ProjectInvoiceGateReader(IProjectBillingSettingsRepository settings)
{
    internal async Task<ProjectInvoiceGate> ReadAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        var stored = await settings.FindAsync(tenantId, projectId, cancellationToken);
        return new ProjectInvoiceGate(stored?.PreInvoiceEnabled ?? false, PurchaseOrderRequired: false, new HashSet<Guid>());
    }
}
