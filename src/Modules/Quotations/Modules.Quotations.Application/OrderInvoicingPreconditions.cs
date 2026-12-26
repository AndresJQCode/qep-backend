using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Identification;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// La única lista de precondiciones para facturar un pedido (tarjeta 819): la marca manual y el facturador externo las exigen con
/// <see cref="EnsureSatisfiedAsync"/>, y la disponibilidad las informa con <see cref="FindUnmetAsync"/>. Una precondición con un tipo de
/// excepción nuevo tiene que sumarse al filtro de <see cref="FindUnmetAsync"/>; mientras no esté, sigue saliendo como 422.
/// </summary>
internal static class OrderInvoicingPreconditions
{
    /// <summary>Lanza la primera que no se cumpla: anulado, ya facturado, sin pagar (si el tenant lo exige), tope del consumidor final,
    /// tipo de persona y campos del cliente facturado.</summary>
    public static async Task EnsureSatisfiedAsync(
        ITenantDirectory tenantDirectory,
        IQuotationCustomerLookup customerLookup,
        Guid tenantId,
        Order order,
        bool requireFullPayment,
        CancellationToken cancellationToken)
    {
        order.EnsureCanInvoice(requireFullPayment);
        // Un pedido guardado antes del tope no se factura como factura simplificada.
        order.EnsureFinalConsumerWithinLimit();
        await BilledPersonTypeRequired.EnsureSatisfiedAsync(tenantDirectory, customerLookup, tenantId, order, cancellationToken);
        await BilledCustomerFieldsRequired.EnsureSatisfiedAsync(tenantDirectory, customerLookup, tenantId, order, cancellationToken);
    }

    /// <summary>El código de la primera que no se cumpla, o <c>null</c>.</summary>
    public static async Task<string?> FindUnmetAsync(
        ITenantDirectory tenantDirectory,
        IQuotationCustomerLookup customerLookup,
        Guid tenantId,
        Order order,
        bool requireFullPayment,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureSatisfiedAsync(tenantDirectory, customerLookup, tenantId, order, requireFullPayment, cancellationToken);
            return null;
        }
        // Sólo las precondiciones son un motivo: una falla de base o un error de otro módulo sigue de largo.
        catch (DomainException exception) when (exception is QuotationsDomainException
            or FinalConsumerOverLimitException
            or BilledPersonTypeRequiredException
            or BilledCustomerFieldRequiredException)
        {
            return exception.Code;
        }
    }
}
