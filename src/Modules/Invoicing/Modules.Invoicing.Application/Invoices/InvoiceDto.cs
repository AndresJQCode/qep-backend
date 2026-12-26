using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>
/// Una factura tal como la pantalla la dibuja. BFF: <c>errorCode</c> viaja ya traducido a un código <c>invoicing.invoice.*</c>, también el de
/// una fila que lo guardó con un nombre anterior (<see cref="InvoicingStoredCodes"/>); <c>provider</c> es con el que se emitió esa factura, que
/// puede no ser el que la empresa tiene hoy y la pantalla no lo puede deducir (los pagos
/// que no suman llegan como <c>invoicing.invoice.totals_mismatch</c> con <c>expectedPaymentsTotal</c>, para que la pantalla muestre el
/// total del proveedor junto al de QEP) y <c>orderChanged</c> dice que el pedido ya no estaba en la versión armada.
/// <c>orderMarkFailed</c> avisa que la factura existe pero el pedido no lleva su marca (se anuló, alguien lo marcó a mano o el envío murió
/// antes de marcarlo); la siguiente tanda del pedido («Generar») reintenta sólo la marca. Lo pone la emisión, de donde el worker lo copia
/// al ítem de la tanda, y lo calculan al leer la lista, sellar y resolver: sólo en la fila del pedido que existe en el proveedor y tiene
/// número, y nunca mientras una tanda sin terminar tenga el pedido (<see cref="InvoiceOrderMark"/>). La de flete siempre viaja en
/// <c>false</c>. <c>hasPdf</c> dice si la pantalla ofrece «Descargar PDF»: la factura existe en el proveedor con su id (la pantalla no
/// puede deducirlo del estado: una resuelta a mano no tiene id). <c>canSendWhatsApp</c> dice si la pantalla ofrece «Enviar por WhatsApp»:
/// la fila tiene PDF <b>y</b> el pedido se puede entregar hoy (canal que se resuelve y cliente con teléfono). La pantalla no puede
/// deducirlo: no ve los canales del tenant ni la elección guardada, y sólo lo calcula la lista; las respuestas de sellar y resolver lo
/// traen en <c>false</c>. <b>Nunca</b> lleva la petición (<c>request_json</c>), la clave de idempotencia ni datos del cliente.
/// <para><c>awaitingConfirmation</c> dice que no se sabe si el proveedor creó la factura (la pantalla no puede pintarla como «Enviando…»);
/// <c>canResend</c> y <c>canResolve</c>, si ofrece «Reintentar» y «Existe» / «No existe»; y <c>missingAvailableAt</c>, desde cuándo se puede
/// declarar que no existe, si todavía hay que esperar. Van calculados porque la pantalla no ve desde cuándo se está mandando ni el plazo
/// seguro de reenvío del proveedor de la fila. <c>canResend</c> va en <c>false</c> mientras una tanda sin terminar tenga el pedido (ítem
/// <c>Pending</c> o <c>Sending</c>): otra tanda respondería 409. <c>canResolveMissing</c> dice si «No existe» se acepta hoy:
/// <c>canResolve</c> y ninguna tanda con el pedido (409); «Existe» sí se acepta. <c>canResolve</c> sólo se ofrece en una <c>Unknown</c> o
/// por confirmar: una que nunca salió el endpoint la acepta, pero ofrecer ahí «Existe / No existe» confunde. La de flete no se ofrece (y el
/// endpoint la rechaza) mientras la del pedido siga abierta: nunca salió.</para>
/// <para><c>canConfirmAnnulment</c> dice si la pantalla ofrece «Ya la anulé»: sólo en la fila del pedido, nunca mientras una tanda sin
/// terminar lo tenga, y cuando toda factura vigente del pedido se puede verificar (o cuando hay que reintentar la marca). La pantalla no
/// puede deducirlo: no ve si cada fila tiene id del proveedor ni las tandas, ni cruza la de flete. <c>orderUnmarkFailed</c> avisa que la
/// factura del pedido quedó <c>Annulled</c> pero el pedido sigue marcado con ese número: la misma acción lo reintenta. Los dos los calculan
/// la lista y la respuesta de la anulación; sellar y resolver los traen en <c>false</c>.</para>
/// <para>Con <c>kind</c> <c>ProjectCharge</c> los campos <c>order…</c> (<c>orderMarkFailed</c>, <c>orderUnmarkFailed</c>,
/// <c>orderChanged</c>) hablan del Cobro, no de un pedido.</para>
/// </summary>
public sealed record InvoiceDto(
    Guid Id,
    string Kind,
    string Status,
    string? Number,
    string? Cufe,
    decimal? ProviderTotal,
    string? ErrorCode,
    string? ErrorDetail,
    decimal? ExpectedPaymentsTotal,
    bool OrderChanged,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    InvoicingProviderRefDto Provider,
    bool OrderMarkFailed = false,
    bool HasPdf = false,
    bool CanSendWhatsApp = false,
    bool AwaitingConfirmation = false,
    bool CanResend = false,
    bool CanResolve = false,
    DateTimeOffset? MissingAvailableAt = null,
    bool CanResolveMissing = false,
    bool CanConfirmAnnulment = false,
    bool OrderUnmarkFailed = false)
{
    /// <param name="queued">Una tanda sin terminar tiene el pedido.</param>
    /// <param name="waitsForOrder">Es la de flete y la del pedido sigue abierta.</param>
    /// <param name="canConfirmAnnulment">Ver <see cref="InvoiceOrderMark.CanConfirmAnnulment"/>.</param>
    /// <param name="orderUnmarkFailed">La fila quedó anulada y el pedido sigue marcado con su número.</param>
    public static InvoiceDto From(
        Invoice invoice,
        InvoiceDtoReader reader,
        DateTimeOffset now,
        bool orderMarkFailed = false,
        bool canSendWhatsApp = false,
        bool queued = false,
        bool waitsForOrder = false,
        bool canConfirmAnnulment = false,
        bool orderUnmarkFailed = false)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(reader);
        var awaitingConfirmation = invoice.IsAwaitingConfirmation(now);
        var canResolve = !waitsForOrder && invoice.OffersResolution(now);
        return new(
            invoice.Id,
            invoice.Kind.ToString(),
            invoice.Status.ToString(),
            invoice.Number,
            invoice.Cufe,
            invoice.ProviderTotal,
            reader.Neutral(invoice.ErrorCode),
            invoice.ErrorDetail,
            invoice.ExpectedPaymentsTotal,
            invoice.OrderChanged,
            invoice.Attempts,
            invoice.CreatedAt,
            invoice.UpdatedAt,
            reader.ProviderRefOf(invoice.ProviderKey),
            orderMarkFailed,
            invoice.HasPdf,
            canSendWhatsApp && invoice.HasPdf,
            awaitingConfirmation,
            !queued && invoice.CanResend(now),
            canResolve,
            canResolve ? invoice.MissingAvailableAt(now) : null,
            canResolve && !queued,
            canConfirmAnnulment,
            orderUnmarkFailed);
    }
}

/// <summary>El PDF de una factura, ya en bytes, con el nombre con que se descarga.</summary>
public sealed record InvoicePdfDto(byte[] Content, string FileName);
