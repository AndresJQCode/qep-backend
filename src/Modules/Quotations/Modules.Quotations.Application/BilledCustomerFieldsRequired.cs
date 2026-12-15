using BuildingBlocks.Domain;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Marcar pagado y facturar exigen (spec 2026-11-10 §3.2 y §3.4; antes, aprobar), según la política de campos del cliente del tenant, el documento del cliente facturado y la
/// ciudad a la que se le envía. Es un 422 de dominio con <c>missingOn</c>: <c>"Customer"</c> (por defecto) si lo que falta está en la
/// ficha del cliente; <c>"BillingParty"</c> si está en la parte de facturación del pedido (el de la tienda sin documento, spec
/// 2026-12-14).
/// </summary>
public sealed class BilledCustomerFieldRequiredException(
    string code, string message, string missingOn = BilledPersonTypeRequired.MissingOnCustomer)
    : DomainException(code, message),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["missingOn"] = missingOn };
}

internal static class BilledCustomerFieldsRequired
{
    public const string DocumentCode = "order.order.billed_document_required";

    public const string ShippingCityCode = "order.order.shipping_city_required";

    /// <summary>
    /// Aplica cuando se factura a la ficha del cliente y, sólo el documento, a la fila de facturación de un pedido de la tienda que
    /// no lo trae (spec 2026-12-14). El consumidor final y las demás filas propias no dependen de la política. Lo barato primero: ni
    /// el tenant se lee en esos casos, ni el cliente si la política no exige nada al facturar. Un cliente que ya no resuelve cuenta
    /// como sin documento y sin ciudad.
    /// </summary>
    public static async Task EnsureSatisfiedAsync(
        ITenantDirectory tenantDirectory,
        IQuotationCustomerLookup customerLookup,
        Guid tenantId,
        Order order,
        CancellationToken cancellationToken)
    {
        var source = OrderBilledParty.SourceFor(order.BillsToFinalConsumer, order.Billing);
        if (source == BilledPartySource.BillingParty)
        {
            await EnsureStorePartyDocumentAsync(tenantDirectory, tenantId, order, cancellationToken);
            return;
        }

        if (source != BilledPartySource.Customer)
        {
            return;
        }

        var policy = await PolicyAsync(tenantDirectory, tenantId, cancellationToken);
        if (!policy.Document.OnBilling && !policy.City.OnBilling)
        {
            return;
        }

        var customer = await customerLookup.FindAsync(tenantId, order.ClientId, cancellationToken);

        if (policy.Document.OnBilling
            && (string.IsNullOrWhiteSpace(customer?.IdentificationType)
                || string.IsNullOrWhiteSpace(customer.IdentificationNumber)))
        {
            throw new BilledCustomerFieldRequiredException(
                DocumentCode,
                "The tenant requires the document of the invoiced customer before marking the order paid or invoicing it.");
        }

        // La ciudad del cliente sólo importa si el envío va a su dirección: con recogida en tienda, sin flete
        // o con una parte de entrega propia no se usa.
        // La contraentrega cuenta como envío, como cuando vivía en ShippingDetails (spec 2026-12-05: la regla no cambia).
        var shipsToTheCustomer = !order.IsStorePickup
            && (order.ShippingDetails != ShippingDetails.None || order.PaymentMode == PaymentMode.CashOnDelivery)
            && order.Shipping is null;
        if (policy.City.OnBilling && shipsToTheCustomer && !HasCity(customer))
        {
            throw new BilledCustomerFieldRequiredException(
                ShippingCityCode,
                "The tenant requires the city of the invoiced customer before marking paid or invoicing an order that ships to them.");
        }
    }

    // La fila propia del pedido de la tienda nace sin documento si la tienda lo tiene opcional: se completa en la facturación
    // del pedido. Las de los demás orígenes ya lo exigieron al crearse.
    private static async Task EnsureStorePartyDocumentAsync(
        ITenantDirectory tenantDirectory, Guid tenantId, Order order, CancellationToken cancellationToken)
    {
        var billing = order.Billing!;
        if (order.Source != OrderSource.Store
            || (!string.IsNullOrWhiteSpace(billing.IdentificationNumber) && billing.IdentificationType is not null))
        {
            return;
        }

        var policy = await PolicyAsync(tenantDirectory, tenantId, cancellationToken);
        if (policy.Document.OnBilling)
        {
            throw new BilledCustomerFieldRequiredException(
                DocumentCode,
                "The tenant requires the document of the billed party before marking the order paid or invoicing it.",
                BilledPersonTypeRequired.MissingOnBillingParty);
        }
    }

    private static async Task<CustomerFieldPolicy> PolicyAsync(
        ITenantDirectory tenantDirectory, Guid tenantId, CancellationToken cancellationToken)
    {
        var settings = await tenantDirectory.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken);
        return settings?.EffectiveCustomerFieldPolicy ?? CustomerFieldPolicy.Default;
    }

    // Un cliente sin país se trata como colombiano (la ficha vieja): ahí la ciudad es el id; fuera de Colombia, el texto.
    private static bool HasCity(QuotationCustomerRef? customer) =>
        customer is not null
        && (string.IsNullOrEmpty(customer.Country) || customer.Country == "CO"
            ? customer.CityId is not null
            : !string.IsNullOrWhiteSpace(customer.CityName));
}
