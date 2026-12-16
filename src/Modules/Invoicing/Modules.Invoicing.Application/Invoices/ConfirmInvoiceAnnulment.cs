using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>«Ya la anulé en el proveedor» (<c>invoicing.invoice.issue</c>), sin cuerpo. Devuelve las filas actuales del pedido, la del pedido
/// primero.</summary>
public sealed record ConfirmInvoiceAnnulmentCommand(Guid TenantId, Guid OrderId) : ICommand<IReadOnlyList<InvoiceDto>>;

/// <summary>
/// Una persona anuló (o borró) en el proveedor las facturas del pedido; QEP lo verifica leyendo cada factura viva por el proveedor de su fila
/// y, <b>sólo si todas lo están</b>, las pasa a <c>Annulled</c> y le quita al pedido la marca de facturado. Ante cualquier duda rechaza sin
/// cambiar nada: soltar un pedido con la factura viva deja facturarlo otra vez y duplica un documento legal.
/// <para>
/// <b>El proveedor primero y el pedido después</b>: las filas se guardan con el candado del pedido y la marca se quita fuera de la
/// transacción. Al revés, un fallo al guardar las filas dejaría el pedido sin marca con la factura todavía <c>Created</c>, y la siguiente
/// emisión lo volvería a marcar con el número anulado. Si lo que falla es la marca, repetir la acción la reintenta sin llamar al proveedor.
/// </para>
/// </summary>
public sealed partial class ConfirmInvoiceAnnulmentHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingOrders orders,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IEnumerable<IInvoicingProvider> providers,
    IClock clock,
    IInvoiceBatchRepository batches,
    InvoicingStoredCodes codes,
    ILogger<ConfirmInvoiceAnnulmentHandler> logger)
    : ICommandHandler<ConfirmInvoiceAnnulmentCommand, IReadOnlyList<InvoiceDto>>
{
    private const string AnnulledOutcome = "annulled";
    private const string DeletedOutcome = "deleted";

    public async Task<IReadOnlyList<InvoiceDto>> HandleAsync(
        ConfirmInvoiceAnnulmentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        var memberId = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, command.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();
        var now = clock.UtcNow;

        IReadOnlyList<Invoice> rows;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            // Las lecturas al proveedor de más abajo van con el candado a propósito: lo que deciden (pasar a Annulled y soltar el pedido) se
            // guarda con él, y entre leer y guardar no puede colarse una emisión, una resolución ni un sellado.
            await unitOfWork.LockOrderAsync(command.OrderId, cancellationToken);
            rows = await invoices.ListByOrderAsync(command.TenantId, command.OrderId, cancellationToken);
            if (rows.Count == 0)
            {
                throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "The order has no invoice.");
            }

            foreach (var row in rows)
            {
                row.ExpireIfStale(now);
            }

            // Soltar las filas mientras el worker puede estar por mandar el pedido es la misma carrera que «No existe».
            if (await batches.FindOpenBatchIdAsync(command.TenantId, command.OrderId, cancellationToken) is not null)
            {
                throw new InvoiceBatchOrderInProgressException([command.OrderId]);
            }

            // La del pedido primero: es la que se consulta primero y la que un rechazo nombra.
            var live = rows.Where(row => row.IsLive).OrderBy(row => row.Kind).ToList();
            if (live.Count > 0)
            {
                await AnnulAsync(live, now, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            else if (AnnulledOrderRow(rows) is null)
            {
                // Sólo hay rechazadas o descartadas: no hay nada que anular. Con la del pedido ya anulada es un reintento de la marca.
                throw new InvoicingDomainException(InvoicingErrorCodes.InvoiceStateInvalid, "The order has no invoice to annul.");
            }
        }

        // Fuera de la transacción: nunca se toman a la vez el candado de este módulo y la escritura del pedido (otro DbContext).
        if (AnnulledOrderRow(rows) is { } annulled)
        {
            await TryUnmarkAsync(annulled, memberId, cancellationToken);
        }

        return await ToDtosAsync(InvoiceSupport.Current(rows), now, cancellationToken);
    }

    // Lo que se lee después del commit no tumba la respuesta (como en InvoiceSavedRead): si no se sabe si una tanda tiene el pedido, se
    // trata como en cola, y una marca que no se puede leer no se avisa. La lista lo vuelve a decir.
    private async Task<IReadOnlyList<InvoiceDto>> ToDtosAsync(
        IReadOnlyList<Invoice> current, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var queued = await InvoiceSavedRead.IsQueuedAsync(batches, current[0], logger, cancellationToken);
        var result = new List<InvoiceDto>(current.Count);
        foreach (var row in current)
        {
            var orderUnmarkFailed = await InvoiceOrderMark.IsStillMarkedAfterAnnulmentAsync(orders, row, logger, cancellationToken);
            result.Add(InvoiceDto.From(
                row,
                InvoiceSupport.ProviderRefOf(providers, row.ProviderKey),
                codes,
                now,
                queued: queued,
                canConfirmAnnulment: InvoiceOrderMark.CanConfirmAnnulment(row, current, queued, orderUnmarkFailed),
                orderUnmarkFailed: orderUnmarkFailed));
        }

        return result;
    }

    // La última fila del pedido, si quedó anulada y con número: de ésa es la marca que hay que quitar.
    private static Invoice? AnnulledOrderRow(IEnumerable<Invoice> rows) =>
        rows.Where(row => row.Kind == InvoiceKind.Order).OrderByDescending(row => row.CreatedAt).FirstOrDefault()
            is { Status: InvoiceStatus.Annulled, Number: not null } latest
                ? latest
                : null;

    // Todo o nada: primero se confirman todas contra el proveedor y sólo entonces se tocan las filas.
    private async Task AnnulAsync(List<Invoice> live, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (live.FirstOrDefault(row => !row.IsAnnulmentVerifiable) is { } unverifiable)
        {
            throw Rejected(InvoicingErrorCodes.InvoiceAnnulmentUnverifiable, unverifiable);
        }

        var confirmed = new List<(Invoice Row, bool Deleted)>(live.Count);
        foreach (var row in live)
        {
            var lookup = await InvoiceSupport.ProviderOf(providers, row.ProviderKey).LookupAsync(InvoiceSupport.RefOf(row), cancellationToken);
            confirmed.Add((row, ConfirmedAsDeleted(row, lookup)));
        }

        foreach (var (row, deleted) in confirmed)
        {
            var fromStatus = row.Status.ToString();
            row.MarkAnnulled(deleted, now);
            InvoiceSupport.Audit(
                auditPublisher,
                executionContext,
                row,
                InvoicingAuditActions.InvoiceAnnulled,
                now,
                deleted ? DeletedOutcome : AnnulledOutcome,
                fromStatus);
        }
    }

    // Si la respuesta confirma la anulación, dice si fue por borrado; si no la confirma, rechaza. Anulada y aprobada por la DIAN a la vez
    // es una respuesta contradictoria.
    private static bool ConfirmedAsDeleted(Invoice row, InvoiceLookupResult lookup) => lookup switch
    {
        InvoiceLookupResult.Found { Annulled: false } => throw Rejected(InvoicingErrorCodes.InvoiceNotAnnulled, row),
        InvoiceLookupResult.Found { AcceptedByTaxAuthority: false } => false,
        InvoiceLookupResult.Deleted => true,
        _ => throw Rejected(InvoicingErrorCodes.InvoiceAnnulmentUnclear, row),
    };

    private static InvoiceAnnulmentRejectedException Rejected(string code, Invoice row) => new(code, row.Kind, row.Number);

    // La anulación ya está guardada: que el pedido no se pueda soltar (otra escritura que ganó dos veces, la base caída) no hace fallar
    // la petición. Repetir la acción reintenta sólo la marca. El log lleva sólo el tipo de la excepción.
    private async Task TryUnmarkAsync(Invoice row, Guid memberId, CancellationToken cancellationToken)
    {
        try
        {
            await orders.UnmarkInvoicedAsync(row.TenantId, row.OrderId, row.ProviderKey, row.Number!, memberId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogUnmarkFailed(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Releasing the order failed ({ExceptionType}) after its invoice was annulled; the annulment stays saved.")]
    private static partial void LogUnmarkFailed(ILogger logger, string exceptionType);
}
