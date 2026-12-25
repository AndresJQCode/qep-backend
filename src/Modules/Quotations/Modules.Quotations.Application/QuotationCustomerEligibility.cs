using System.Diagnostics.CodeAnalysis;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// US-1/US-18: no se cotiza a un cliente inexistente, sin CUC, inactivo o con la ficha incompleta. Mismo criterio que
/// <c>ProductImageResolver</c> en Catalog — sin FK real que respalde la referencia (es blanda,
/// hacia otro módulo), esta comprobación es la única red.
/// </summary>
internal static class QuotationCustomerEligibility
{
    public const string NotFoundCode = "quotation.quotation.client_not_found";

    // [NotNull] documenta para el analisis de nulabilidad lo que el metodo ya garantiza en
    // runtime: si vuelve sin tirar, `customer` no es null — sin esto, cualquier llamador que
    // lea un campo de `customer` despues de `Ensure` (CreateQuotation.cs necesita
    // WithRetention/VatSurplus para el snapshot de totales) se topa con CS8602.
    public static void Ensure(
        [NotNull] QuotationCustomerRef? customer, Guid tenantId, Guid clientId, string? field = null)
    {
        // Mismo código para "no existe" y "es de otro tenant": distinguirlos le confirmaría al
        // llamador que el id existe en otro tenant, que es justo lo que la frontera esconde.
        if (customer is null || customer.TenantId != tenantId)
        {
            throw NotFound(field);
        }

        // Spec 2026-10-10 §6.3 (D-A4): antes que client_cuc_missing. Un incompleto tampoco tiene CUC, y sin este
        // orden la pantalla diría «falta el CUC» en vez de «completa la ficha». Cubre crear, cambiar cliente, enviar y
        // convertir en pedido: los cuatro llamadores de Ensure.
        if (!customer.IsComplete)
        {
            throw Rejected(
                "quotation.quotation.client_incomplete", "La ficha del cliente está incompleta. Complétala primero.", field);
        }

        if (string.IsNullOrWhiteSpace(customer.Cuc))
        {
            throw Rejected(
                "quotation.quotation.client_cuc_missing",
                "El cliente no tiene CUC. Completa su ficha primero.",
                field);
        }

        if (!customer.IsActive)
        {
            throw Rejected("quotation.quotation.client_inactive", "El cliente está inactivo.", field);
        }
    }

    /// <summary>El rechazo de un cliente que no existe en el tenant. Aparte porque también lo responde el alta cuando el
    /// cliente desaparece mientras se guarda.</summary>
    public static QuotationsDomainException NotFound(string? field) =>
        Rejected(NotFoundCode, "El cliente no existe en tu empresa.", field);

    // Con `field`, el 422 lleva el mapa `errors` y la pantalla marca el selector del cliente (spec 794).
    private static QuotationsDomainException Rejected(string code, string message, string? field) =>
        field is null
            ? new QuotationsDomainException(code, message)
            : new QuotationsDomainException(
                code, message, new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
}
