namespace Modules.Quotations.Application;

/// <summary>
/// Los nombres de los eventos de otros módulos que Quotations consume (spec 2026-12-15). Cada uno es una copia del que publica
/// <c>Modules.Support</c> (<c>SupportIntegrationEventNames</c>): Quotations no referencia a Soporte, y
/// <c>ProjectQuotationTaskEventsParityTests</c> (Bootstrapper) amarra las copias con el nombre del productor y con el literal del contrato.
/// </summary>
public static class QuotationsSubscribedEvents
{
    /// <summary><c>support.ticket.assignee-released.v1</c>: un responsable dejó de serlo de una tarea o ticket. Con
    /// <see cref="SupportReassignedReason"/> sobre una tarea, es la reasignación que mueve al estimador de la cotización.</summary>
    public const string SupportAssigneeReleased = "support.ticket.assignee-released.v1";

    /// <summary>El <c>reason</c> de <see cref="SupportAssigneeReleased"/> cuando la tarea pasó a otro responsable (la razón se
    /// compara por su texto: es contrato del evento de Soporte).</summary>
    public const string SupportReassignedReason = "Reassigned";

    /// <summary><c>customers.customer.tax-data-changed.v1</c> (spec 901 §3.1): cambió el excedente de IVA, las retenciones o los
    /// municipios de agente de un cliente. Copia del que publica <c>Modules.Customers</c>
    /// (<c>CustomersIntegrationEvents</c>), amarrada por <c>CustomerTaxDataChangedEventParityTests</c>.</summary>
    public const string CustomerTaxDataChanged = "customers.customer.tax-data-changed.v1";

    /// <summary><c>catalog.pricing.changed.v1</c> (spec 903 §3.1): cambió algo que fija el precio o el impuesto de una línea. Copia
    /// del que publica <c>Modules.Catalog</c> (<c>CatalogIntegrationEvents</c>), amarrada por
    /// <c>CatalogPricingChangedEventParityTests</c>.</summary>
    public const string CatalogPricingChanged = "catalog.pricing.changed.v1";
}
