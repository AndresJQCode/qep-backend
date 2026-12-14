using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;

namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>
/// El lease del envío con SQL crudo en la conexión del DbContext, en autocommit (el handler no tiene transacción abierta mientras
/// manda el mensaje). El mismo patrón de <c>ShopifyReconcileLeases</c>: <c>RETURNING</c> devuelve el vencimiento que quedó, y ése es el
/// «token» con el que se suelta.
/// </summary>
internal sealed class DocumentSendLeases(QuotationsDbContext dbContext) : IDocumentSendLeases
{
    // Sin componer: EF mandaría el RETURNING como subconsulta y un INSERT no lo es. El WHERE del DO UPDATE es lo que decide la carrera: con
    // un lease vigente no actualiza nada y no devuelve filas.
    public async Task<DateTimeOffset?> TryAcquireAsync(
        Guid tenantId, SendLeaseDocument kind, Guid documentId, TimeSpan duration, CancellationToken cancellationToken)
    {
        var name = kind.ToString();
        var taken = await dbContext.Database.SqlQuery<DateTimeOffset>(
            $"""
            INSERT INTO quotations.document_send_leases AS lease (tenant_id, document_kind, document_id, lease_until)
            VALUES ({tenantId}, {name}, {documentId}, now() + {duration})
            ON CONFLICT (tenant_id, document_kind, document_id) DO UPDATE SET lease_until = EXCLUDED.lease_until
            WHERE lease.lease_until IS NULL OR lease.lease_until < now()
            RETURNING lease.lease_until AS "Value"
            """).ToListAsync(cancellationToken);
        return taken.Count == 1 ? taken[0] : null;
    }

    // Sólo si el lease sigue siendo el que este envío tomó. Si venció y otro envío lo tomó, es suyo.
    public Task ReleaseAsync(
        Guid tenantId, SendLeaseDocument kind, Guid documentId, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        var name = kind.ToString();
        return dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE quotations.document_send_leases SET lease_until = NULL
            WHERE tenant_id = {tenantId} AND document_kind = {name} AND document_id = {documentId} AND lease_until = {leaseUntil}
            """,
            cancellationToken);
    }
}
