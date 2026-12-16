using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>La factura armada de un pedido sin mandarla (<c>invoicing.invoice.issue</c>).</summary>
public sealed record PreviewInvoiceQuery(Guid TenantId, Guid OrderId) : IQuery<InvoicePreviewDto>;

/// <summary>Un pago propuesto. BFF: <c>providerPaymentTypeId</c> es el id de la forma de pago en el proveedor de la empresa, el mismo que
/// vuelve en el cuerpo de la tanda si quien factura lo cambia; <c>proofId</c> es nulo en el saldo sin soporte.</summary>
public sealed record InvoiceDraftPaymentDto(Guid? ProofId, string ProviderPaymentTypeId, decimal Value, DateOnly DueDate);

/// <summary>Una factura que se mandaría: su tipo, lo que suman sus pagos y los pagos propuestos.</summary>
public sealed record InvoiceDraftDto(string Kind, decimal Total, IReadOnlyList<InvoiceDraftPaymentDto> Payments);

/// <summary>El total del pedido y el que suman sus ítems, cuando no cuadran.</summary>
public sealed record InvoiceTotalsMismatchDto(decimal QepTotal, decimal ComputedTotal);

/// <summary>BFF: la pantalla dibuja una de las tres cosas y las tres viajan siempre, vacías o nulas las que no aplican: los borradores, todo lo
/// que falta junto o el descuadre. Lo que falta del pedido es una respuesta y no un error, para que la pantalla lo muestre en su lugar.</summary>
public sealed record InvoicePreviewDto(
    IReadOnlyList<InvoiceDraftDto> Drafts,
    IReadOnlyList<InvoiceMissingDto> Missing,
    InvoiceTotalsMismatchDto? TotalsMismatch);

/// <summary>
/// El proveedor arma la factura en modo <see cref="InvoicePreparationMode.Preview"/>: no la crea ni escribe en él. El pedido se valida con las
/// mismas precondiciones de la marca manual, y la empresa, la asignación, la moneda y la configuración son 422 como al generar. No toma el
/// candado del pedido ni el compartido de la asignación: no guarda nada que dependa de ellos.
/// </summary>
public sealed class PreviewInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoicingOrders orders,
    ICompanyInvoicingProviderRepository assignments,
    IEnumerable<IInvoicingProvider> providers) : IQueryHandler<PreviewInvoiceQuery, InvoicePreviewDto>
{
    public async Task<InvoicePreviewDto> HandleAsync(PreviewInvoiceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);

        var order = await orders.FindForInvoicingAsync(query.TenantId, query.OrderId, cancellationToken)
            ?? throw new ResourceNotFoundException("order.order.not_found", $"Order '{query.OrderId}' was not found.");
        if (order.CompanyId is not { } companyId)
        {
            throw InvoiceSupport.NoCompany();
        }

        var assignment = await assignments.FindAsync(query.TenantId, companyId, cancellationToken);
        if (assignment is not { ProviderKey: { } providerKey, ConnectionId: { } connectionId })
        {
            throw InvoiceSupport.NoConnection();
        }

        var preparation = await InvoiceSupport.ProviderOf(providers, providerKey).PrepareAsync(
            new InvoicePreparationRequest(query.TenantId, connectionId, query.OrderId, [], InvoicePreparationMode.Preview),
            cancellationToken);
        return preparation switch
        {
            InvoicePreparation.Ready ready => new InvoicePreviewDto(
                [
                    .. ready.Drafts.Select(draft => new InvoiceDraftDto(
                        draft.Kind.ToString(),
                        draft.Total,
                        [.. draft.Payments.Select(payment => new InvoiceDraftPaymentDto(
                            payment.ProofId, payment.ProviderPaymentTypeId, payment.Value, payment.DueDate))])),
                ],
                [],
                null),
            InvoicePreparation.NotReady notReady => new InvoicePreviewDto(
                [], [.. notReady.Missing.Select(value => new InvoiceMissingDto(value.Code, value.Reference, value.Label))], null),
            InvoicePreparation.TotalsMismatch mismatch => new InvoicePreviewDto(
                [], [], new InvoiceTotalsMismatchDto(mismatch.QepTotal, mismatch.ComputedTotal)),
            InvoicePreparation.Refused refused => throw InvoiceSupport.RefusedBy(refused.Reason),
            _ => throw new InvalidOperationException("Unknown preparation."),
        };
    }
}
