namespace Bootstrapper;

/// <summary>Los ids en el proveedor de las facturas <b>emitidas</b> más recientes de una conexión: <c>Created</c>, <c>Stamped</c> o
/// <c>StampRejected</c> con <c>provider_invoice_id</c> (la lista de <c>Invoice.HasPdf</c>), del proveedor dado, de la más nueva a la más
/// vieja, a lo sumo <paramref name="limit"/>. Lectura suelta, sin candado.</summary>
internal interface IConnectionIssuedInvoices
{
    Task<IReadOnlyList<string>> ListLatestIssuedIdsAsync(
        Guid tenantId, Guid connectionId, string providerKey, int limit, CancellationToken cancellationToken);
}
