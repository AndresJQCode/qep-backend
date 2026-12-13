namespace Modules.Quotations.Application;

/// <summary>Qué documento se está enviando por WhatsApp. Se guarda por nombre en <c>document_send_leases.document_kind</c>.</summary>
public enum SendLeaseDocument
{
    Quotation,
    Order,
}

/// <summary>
/// Spec 2026-12-11 §2: el lease del envío de una cotización o de un pedido por WhatsApp. Un mensaje que ya salió no se deshace, así que
/// el segundo «Enviar» del mismo documento (doble clic, dos pestañas, dos réplicas) no puede empezar mientras el primero sigue en curso.
/// Vive en su propia tabla y no en el agregado: tomarlo no sube <c>Quotation.Version</c> ni <c>Order.Version</c> (enviar un pedido no
/// cambia su versión), y las tablas de cotizaciones y pedidos tienen lectores con SQL crudo que listan sus columnas.
/// <para>Las dos operaciones corren en su propia sentencia (autocommit), fuera de la transacción del handler: el lease es visible para
/// los demás desde que se toma.</para>
/// </summary>
public interface IDocumentSendLeases
{
    /// <summary>Toma el lease del documento por <paramref name="duration"/>. Devuelve su vencimiento, que hace de token para soltarlo, o
    /// <c>null</c> si otro envío lo tiene vigente. Un lease vencido se toma de nuevo (el proceso que lo dejó murió).</summary>
    Task<DateTimeOffset?> TryAcquireAsync(
        Guid tenantId, SendLeaseDocument kind, Guid documentId, TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>Suelta el lease sólo si sigue siendo el que <paramref name="leaseUntil"/> identifica: si venció y otro envío lo tomó,
    /// es de ese envío.</summary>
    Task ReleaseAsync(
        Guid tenantId, SendLeaseDocument kind, Guid documentId, DateTimeOffset leaseUntil, CancellationToken cancellationToken);
}
