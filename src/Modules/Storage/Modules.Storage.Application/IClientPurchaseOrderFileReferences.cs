namespace Modules.Storage.Application;

/// <summary>
/// Tarjeta 664: antes de soltar el archivo de una orden de compra del cliente, Storage pregunta cuáles de los ids siguen nombrados por una
/// orden de la empresa, también una anulada. Storage no referencia Proyectos: el adaptador vive en Bootstrapper.
/// </summary>
public interface IClientPurchaseOrderFileReferences
{
    /// <summary>El subconjunto de <paramref name="fileIds"/> que alguna orden de la empresa nombra.</summary>
    Task<IReadOnlySet<Guid>> FindReferencedAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);
}
