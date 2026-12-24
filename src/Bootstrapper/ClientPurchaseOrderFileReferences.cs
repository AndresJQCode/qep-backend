using Modules.Projects.Application;
using Modules.Storage.Application;

namespace Bootstrapper;

/// <summary>
/// Tarjeta 664: le responde a Storage qué archivos de órdenes de compra del cliente siguen nombrados, con el repositorio de Proyectos. Sin
/// este registro el contenedor no se arma y el barrido no suelta nada.
/// </summary>
internal sealed class ClientPurchaseOrderFileReferences(IClientPurchaseOrderRepository orders) : IClientPurchaseOrderFileReferences
{
    public Task<IReadOnlySet<Guid>> FindReferencedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
        orders.FindNamedFilesAsync(tenantId, fileIds, cancellationToken);
}
