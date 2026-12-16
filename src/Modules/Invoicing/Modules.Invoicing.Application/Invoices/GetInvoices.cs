using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Las facturas vigentes de un pedido (<c>invoicing.invoice.issue</c>).</summary>
public sealed record GetInvoicesQuery(Guid TenantId, Guid OrderId) : IQuery<IReadOnlyList<InvoiceDto>>;

/// <summary>
/// Las filas vigentes del pedido, una por tipo (la del pedido y, si hay, la de flete), o 404 si nunca se facturó. Si el último intento de un
/// tipo fue rechazado, esa fila sigue a la vista para que la pantalla muestre el rechazo. Leer es el momento de la transición perezosa: una
/// <c>Pending</c> de más del plazo seguro de su proveedor pasa a <c>Unknown</c>. Nunca devuelve la petición. La fila del pedido que existe en
/// el proveedor avisa con <c>orderMarkFailed</c> si el pedido no lleva su marca (<see cref="InvoiceOrderMark"/>), y la anulada, con
/// <c>orderUnmarkFailed</c> si todavía la lleva; <c>canConfirmAnnulment</c> dice si se ofrece «Ya la anulé».
/// </summary>
public sealed partial class GetInvoicesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IClock clock,
    IInvoiceWhatsApp whatsApp,
    IInvoiceBatchRepository batches,
    IInvoicingOrders orders,
    IEnumerable<IInvoicingProvider> providers,
    InvoicingStoredCodes codes,
    ILogger<GetInvoicesHandler> logger) : IQueryHandler<GetInvoicesQuery, IReadOnlyList<InvoiceDto>>
{
    public async Task<IReadOnlyList<InvoiceDto>> HandleAsync(GetInvoicesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);

        var rows = await invoices.ListByOrderAsync(query.TenantId, query.OrderId, cancellationToken);
        if (rows.Count == 0)
        {
            throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "The order has no invoice.");
        }

        var now = clock.UtcNow;
        var expired = false;
        foreach (var row in rows)
        {
            expired |= row.ExpireIfStale(now);
        }

        if (expired)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        // Una sola pregunta por petición, y ninguna si ninguna fila tiene PDF: es el camino caliente de la pantalla del pedido.
        var current = InvoiceSupport.Current(rows);
        var canSend = current.Any(row => row.HasPdf) && await CanSendAsync(query, cancellationToken);
        // Después de leer las filas y antes de leer la marca: el worker marca el pedido mientras la tanda todavía lo tiene, así que una
        // tanda que ya lo soltó no deja un aviso de paso.
        var queued = await batches.FindOpenBatchIdAsync(query.TenantId, query.OrderId, cancellationToken) is not null;
        var result = new List<InvoiceDto>(current.Count);
        foreach (var row in current)
        {
            var orderMarkFailed = await InvoiceOrderMark.IsMissingAsync(orders, row, queued, logger, cancellationToken);
            var waitsForOrder = InvoiceSupport.IsFreightWaitingForTheOrder(row, current);
            var orderUnmarkFailed = await InvoiceOrderMark.IsStillMarkedAfterAnnulmentAsync(orders, row, logger, cancellationToken);
            var canConfirmAnnulment = InvoiceOrderMark.CanConfirmAnnulment(row, current, queued, orderUnmarkFailed);
            result.Add(InvoiceDto.From(
                row, InvoiceSupport.ProviderRefOf(providers, row.ProviderKey), codes, now, orderMarkFailed, canSend, queued, waitsForOrder,
                canConfirmAnnulment, orderUnmarkFailed));
        }

        return result;
    }

    // `canSendWhatsApp` es una pista opcional: si la pregunta falla por lo que sea, la lista sigue entera (con Created y Rejected a la
    // vista) y la pista queda en false. La cancelación de la petición sí sube (un timeout del HttpClient llega como TaskCanceledException
    // y no cuenta como tal). El log lleva sólo el tipo de la excepción: ni ids, ni teléfono, ni URL.
    private async Task<bool> CanSendAsync(GetInvoicesQuery query, CancellationToken cancellationToken)
    {
        try
        {
            return await whatsApp.CanSendAsync(query.TenantId, query.OrderId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogCanSendFailed(exception.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Checking whether the invoice can be sent by WhatsApp failed ({ExceptionType}); the list is returned without the hint.")]
    private partial void LogCanSendFailed(string exceptionType);
}
