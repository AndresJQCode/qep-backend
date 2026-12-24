using Microsoft.Extensions.Logging;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Tenancy.Application;

namespace Modules.Storage.Infrastructure.UnreferencedFiles;

// Tarjeta 664: suelta el archivo de una orden de compra del cliente que ninguna orden nombra desde hace más de 24 h (una subida que nunca
// se guardó). Borra lógico, como los barridos de plantillas y chatbots: la purga directa es de los datos de salud.
internal sealed class ClientPurchaseOrderFileSweep(
    IUnreferencedFileCandidates files,
    IClientPurchaseOrderFileReferences references,
    UnreferencedFileReleaser releaser,
    ITenantDeletionState deletionState,
    ILogger<ClientPurchaseOrderFileSweep> logger) : UnreferencedFileSweep(files, releaser, deletionState, logger)
{
    internal const string UnreferencedReason = "client_purchase_order_file_unreferenced";

    public override FileOwnerType OwnerType => FileOwnerType.ClientPurchaseOrder;

    protected override string Reason => UnreferencedReason;

    protected override Task<IReadOnlySet<Guid>> FindReferencedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
        references.FindReferencedAsync(tenantId, fileIds, cancellationToken);
}
