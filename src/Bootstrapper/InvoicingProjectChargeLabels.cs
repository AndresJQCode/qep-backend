using Modules.Invoicing.Application;
using Modules.Projects.Application;

namespace Bootstrapper;

/// <summary>El adaptador de <see cref="IInvoicingProjectChargeLabels"/> (tarjeta 757) sobre <see cref="IProjectChargeLabels"/> de Proyectos:
/// sólo traduce. Vive en Bootstrapper porque Invoicing no referencia a Projects.</summary>
internal sealed class InvoicingProjectChargeLabels(IProjectChargeLabels labels) : IInvoicingProjectChargeLabels
{
    public async Task<IReadOnlyDictionary<Guid, InvoicingProjectChargeLabel>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
        (await labels.ListAsync(tenantId, chargeIds, cancellationToken)).ToDictionary(
            label => label.Key, label => new InvoicingProjectChargeLabel(label.Value.ProjectId, label.Value.ProjectName));
}
