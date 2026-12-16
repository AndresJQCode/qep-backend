using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Reintenta el envío a la DIAN de una factura ya creada (<c>invoicing.invoice.issue</c>). <paramref name="Kind"/> es
/// <c>Order</c> por defecto.</summary>
public sealed record StampInvoiceCommand(Guid TenantId, Guid OrderId, string? Kind) : ICommand<InvoiceDto>;

public sealed class StampInvoiceValidator : AbstractValidator<StampInvoiceCommand>
{
    public StampInvoiceValidator() =>
        RuleFor(command => command.Kind).Must(InvoiceSupport.IsKind);
}

/// <summary>
/// La DIAN rechazó la factura (o el envío quedó pendiente) y, después de corregir en el proveedor, la persona la vuelve a mandar. Sólo una
/// <c>Created</c> o <c>StampRejected</c> con id del proveedor; con el candado del pedido, para no estampar dos veces a la vez. Aceptada →
/// <c>Stamped</c> con el CUFE; rechazada → <c>StampRejected</c> con los errores que da el proveedor; sin respuesta → 503
/// <c>invoicing.provider_unavailable</c> y la fila no cambia. Se manda por el proveedor de la fila con la conexión de la fila, aunque la empresa
/// haya cambiado de proveedor. El pedido no se toca: ya está marcado.
/// <para>El HTTP a la DIAN corre dentro del candado, a propósito: no hay un reclamo persistido del sellado, así que lo único que evita
/// mandar dos veces es que el segundo sellado, al tomar el candado, ve la fila ya <c>Stamped</c> y responde 422
/// <c>invoicing.invoice.state_invalid</c>. Costo aceptado y motivo: <see cref="IInvoicingUnitOfWork.LockOrderAsync"/>.</para>
/// </summary>
public sealed class StampInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IClock clock,
    IValidator<StampInvoiceCommand> validator,
    IInvoiceBatchRepository batches,
    IInvoicingOrders orders,
    InvoicingStoredCodes codes,
    ILogger<StampInvoiceHandler> logger) : ICommandHandler<StampInvoiceCommand, InvoiceDto>
{
    public async Task<InvoiceDto> HandleAsync(StampInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var kind = InvoiceSupport.ParseKind(command.Kind);

        Invoice row;
        DateTimeOffset now;
        await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
        {
            await unitOfWork.LockOrderAsync(command.OrderId, cancellationToken);
            row = (await invoices.ListByOrderAsync(command.TenantId, command.OrderId, cancellationToken))
                .Where(value => value.Kind == kind && value.IsLive)
                .OrderByDescending(value => value.CreatedAt)
                .FirstOrDefault()
                ?? throw new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "The order has no current invoice of that kind.");
            if (!row.CanStamp)
            {
                throw new InvoicingDomainException(
                    InvoicingErrorCodes.InvoiceStateInvalid, "Only an invoice created at the provider and not yet sent to the DIAN can be stamped.");
            }

            var provider = InvoiceSupport.ProviderOf(providers, row.ProviderKey);
            now = clock.UtcNow;
            switch (await provider.SendToTaxAuthorityAsync(InvoiceSupport.RefOf(row), cancellationToken))
            {
                case InvoiceStampResult.Stamped stamped:
                    row.MarkStamped(stamped.TaxAuthorityId, now);
                    break;
                case InvoiceStampResult.Rejected rejected:
                    row.MarkStampRejected(rejected.ErrorCode ?? InvoicingErrorCodes.InvoiceStampRejected, rejected.ErrorDetail, now);
                    break;
                default:
                    // Sin respuesta (un servicio del proveedor caído no es un rechazo de la DIAN): la factura sigue Created y se reintenta.
                    throw new ServiceUnavailableException(
                        InvoicingErrorCodes.ProviderUnavailable, "The invoicing provider did not answer; try sending the invoice to the DIAN again.");
            }

            // La DIAN ya contestó y no se deshace: guardar su respuesta no depende de que el llamador siga ahí. Un None sólo en esto; las
            // llamadas al proveedor y la espera del candado siguen cancelables.
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
        }

        return await InvoiceSavedRead.ToDtoAsync(batches, orders, providers, codes, row, now, logger, cancellationToken);
    }
}
