using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>La respuesta de sellar y de resolver: la fila <b>ya guardada</b>, con lo que se lee después del commit. Nada de eso puede hacer
/// fallar la petición: la operación ya está hecha (hasta un sellado ante la DIAN) y repetirla respondería 422. La anulación arma sus filas
/// aparte y comparte <see cref="IsQueuedAsync"/>.</summary>
internal static partial class InvoiceSavedRead
{
    public static async Task<InvoiceDto> ToDtoAsync(
        IInvoiceBatchRepository batches,
        IInvoicingOrders orders,
        InvoiceDtoReader reader,
        Invoice row,
        DateTimeOffset now,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var queued = await IsQueuedAsync(batches, row, logger, cancellationToken);
        var orderMarkFailed = await InvoiceOrderMark.IsMissingAsync(orders, row, queued, logger, cancellationToken);
        return InvoiceDto.From(
            row, reader, now, orderMarkFailed, queued: queued);
    }

    // Sin respuesta se asume lo conservador, que alguna tanda tiene el pedido: no se ofrece reenviar ni se avisa de la marca, y la próxima
    // lectura del pedido lo dice bien. La cancelación de quien llama sí sube, como en el resto de las lecturas: ya no hay a quién
    // responder. El log lleva sólo el tipo de la excepción.
    internal static async Task<bool> IsQueuedAsync(
        IInvoiceBatchRepository batches, Invoice row, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            // Una factura sin pedido (la de un Cobro de proyecto) no está en ninguna tanda.
            return row.OrderId is { } orderId
                && await batches.FindOpenBatchIdAsync(row.TenantId, orderId, cancellationToken) is not null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogQueueReadFailed(logger, exception.GetType().Name);
            return true;
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reading whether a batch holds the order failed ({ExceptionType}) after the invoice was saved; the answer treats it as queued.")]
    private static partial void LogQueueReadFailed(ILogger logger, string exceptionType);
}
