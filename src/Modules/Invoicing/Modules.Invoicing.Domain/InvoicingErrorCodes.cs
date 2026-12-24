namespace Modules.Invoicing.Domain;

/// <summary>
/// Códigos estables de error de Facturación electrónica (spec 2026-12-15 §2). El mapeo a HTTP vive en <c>ApiExceptionHandler</c>;
/// acá sólo el contrato.
/// </summary>
public static class InvoicingErrorCodes
{
    /// <summary>409: la conexión que se suelta tiene facturas en envío o por confirmar.</summary>
    public const string AssignmentOpenInvoices = "invoicing.assignment.open_invoices";

    /// <summary>409: la conexión ya factura para otra empresa.</summary>
    public const string AssignmentConnectionTaken = "invoicing.assignment.connection_taken";

    /// <summary>422 (campo <c>connectionId</c>): ningún proveedor de facturación lista esa conexión.</summary>
    public const string AssignmentConnectionInvalid = "invoicing.assignment.connection_invalid";

    /// <summary>422 (campo <c>companyId</c>): la empresa no está activa o ya no existe. No está en el contrato aprobado: el candado
    /// de referencias de la empresa exige un código para «la empresa ya no está» (spec §8, D-3).</summary>
    public const string AssignmentCompanyInvalid = "invoicing.assignment.company_invalid";

    /// <summary>409: la conexión no se puede usar (pausada, con la clave rechazada, ilegible…) o el proveedor de la factura ya no está
    /// registrado; el motivo viaja en <c>details</c>.</summary>
    public const string ConnectionUnavailable = "invoicing.connection_unavailable";

    /// <summary>503: el proveedor no contestó o respondió un error transitorio.</summary>
    public const string ProviderUnavailable = "invoicing.provider_unavailable";

    /// <summary>502: el proveedor contestó algo que no se entiende.</summary>
    public const string UnexpectedResponse = "invoicing.unexpected_response";

    // Facturas. Son los mismos sufijos de los códigos que responden las rutas viejas del proveedor: esas rutas los traducen en Bootstrapper.

    /// <summary>422: el pedido no está listo para facturar; <c>details.missing</c> trae todo lo que falta.</summary>
    public const string InvoiceNotReady = "invoicing.invoice.not_ready";

    /// <summary>422: los ítems no cuadran con el total del pedido (más de un peso), o el proveedor rechazó los pagos por no sumar su
    /// total.</summary>
    public const string InvoiceTotalsMismatch = "invoicing.invoice.totals_mismatch";

    /// <summary>422: los comprobantes de pago suman más que el neto del pedido.</summary>
    public const string InvoicePaymentsExceedTotal = "invoicing.invoice.payments_exceed_total";

    /// <summary>422: el cuerpo nombra un comprobante que no es del pedido.</summary>
    public const string InvoicePaymentsMismatch = "invoicing.invoice.payments_mismatch";

    /// <summary>422: sólo se factura en pesos colombianos.</summary>
    public const string InvoiceCurrencyUnsupported = "invoicing.invoice.currency_unsupported";

    /// <summary>422: la cuenta de cobro del pedido no tiene empresa.</summary>
    public const string InvoiceNoCompany = "invoicing.invoice.no_company";

    /// <summary>422: la empresa del pedido no tiene una conexión de facturación configurada.</summary>
    public const string InvoiceNoConnection = "invoicing.invoice.no_connection";

    /// <summary>409: el índice único parcial de las facturas (una factura vigente por pedido y tipo).</summary>
    public const string InvoiceAlreadyExists = "invoicing.invoice.already_exists";

    /// <summary>422: la factura no está en el estado que la acción exige (resolver sólo desde <c>Unknown</c> o una <c>Pending</c> que no se
    /// esté mandando, estampar sólo una creada).</summary>
    public const string InvoiceStateInvalid = "invoicing.invoice.state_invalid";

    /// <summary>422: se declaró que la factura no existe antes de tiempo; <c>details.availableAt</c> dice desde cuándo se puede.</summary>
    public const string InvoiceResolveTooEarly = "invoicing.invoice.resolve_too_early";

    /// <summary>404: el pedido no tiene factura de ese tipo.</summary>
    public const string InvoiceNotFound = "invoicing.invoice.not_found";

    /// <summary>422: una factura vigente del pedido no se puede verificar en el proveedor (está por confirmar, es <c>Unknown</c> o se
    /// resolvió a mano sin id); <c>details = { kind, number }</c>.</summary>
    public const string InvoiceAnnulmentUnverifiable = "invoicing.invoice.annulment_unverifiable";

    /// <summary>422: el proveedor dice que la factura no está anulada; <c>details = { kind, number }</c>.</summary>
    public const string InvoiceNotAnnulled = "invoicing.invoice.not_annulled";

    /// <summary>422: la respuesta del proveedor no se reconoce o es contradictoria, así que no se libera nada;
    /// <c>details = { kind, number }</c>.</summary>
    public const string InvoiceAnnulmentUnclear = "invoicing.invoice.annulment_unclear";

    // El motivo por el que una factura quedó Annulled: no son respuestas HTTP, viajan en la fila (`error_code`) y en el ítem de la tanda.

    /// <summary>Una persona la anuló en el proveedor y QEP lo verificó.</summary>
    public const string InvoiceAnnulledByProvider = "invoicing.invoice.annulled_by_provider";

    /// <summary>Una persona la borró en el proveedor y QEP lo verificó.</summary>
    public const string InvoiceDeletedByProvider = "invoicing.invoice.deleted_by_provider";

    // El motivo por el que una factura sigue Pending: no son respuestas HTTP, viajan en la fila (`error_code`) y la pantalla las traduce.

    /// <summary>El proveedor no contestó a tiempo.</summary>
    public const string InvoiceTimeout = "invoicing.invoice.timeout";

    /// <summary>No hubo conexión con el proveedor.</summary>
    public const string InvoiceNetwork = "invoicing.invoice.network";

    /// <summary>El proveedor pidió esperar (límite de peticiones).</summary>
    public const string InvoiceRateLimited = "invoicing.invoice.rate_limited";

    /// <summary>El proveedor falló o no se pudo llamar por algo que el tenant no puede corregir (configuración del servidor).</summary>
    public const string InvoiceUnavailable = "invoicing.invoice.unavailable";

    /// <summary>El proveedor contestó un error de servicio: la factura no salió por una caída suya, no por la plataforma ni por los datos
    /// del pedido. Reintenta en unos minutos.</summary>
    public const string InvoiceProviderService = "invoicing.invoice.provider_service";

    /// <summary>El envío se cortó sin registrar resultado (el proceso murió o se redesplegó): no se sabe si la factura salió.</summary>
    public const string InvoiceInterrupted = "invoicing.invoice.interrupted";

    /// <summary>La factura del pedido existe en el proveedor y la de flete sigue <c>Pending</c>, haya salido o no. Sólo viaja en un ítem
    /// de tanda: la pantalla avisa que la del pedido no se vuelve a crear y que falta la de flete.</summary>
    public const string InvoiceFreightPending = "invoicing.invoice.freight_pending";

    /// <summary>La factura del pedido existe en el proveedor y la de flete no se creó (el proveedor la rechazó o alguien declaró que no
    /// existe): QEP no la vuelve a armar. Sólo viaja en un ítem de tanda.</summary>
    public const string InvoiceFreightNotCreated = "invoicing.invoice.freight_not_created";

    /// <summary>La factura del pedido existe en el proveedor y no se sabe si la de flete también (<c>Unknown</c>): la resuelve una
    /// persona desde el pedido. Sólo viaja en un ítem de tanda.</summary>
    public const string InvoiceFreightUnconfirmed = "invoicing.invoice.freight_unconfirmed";

    /// <summary>Una persona declaró que la factura por confirmar no existe en el proveedor (lo dice la tanda que la había dejado así).</summary>
    public const string InvoiceResolvedMissing = "invoicing.invoice.resolved_missing";

    /// <summary>El proveedor rechazó los datos de la factura: no se creó y el pedido queda libre.</summary>
    public const string InvoiceRejected = "invoicing.invoice.rejected";

    /// <summary>La autoridad tributaria rechazó la factura y el proveedor no dio un código propio: viaja en la fila.</summary>
    public const string InvoiceStampRejected = "invoicing.invoice.stamp_rejected";

    /// <summary>La factura de flete se descartó porque la del pedido fue rechazada: nunca se mandó.</summary>
    public const string InvoiceOrderRejected = "invoicing.invoice.order_rejected";

    // Llamadas fallidas.

    /// <summary>404: la llamada fallida no existe en el tenant (o ya venció a los 7 días).</summary>
    public const string CallFailureNotFound = "invoicing.call_failure.not_found";

    // Tandas.

    /// <summary>422: una tanda de facturación lleva entre 1 y 50 pedidos.</summary>
    public const string InvoiceBatchSize = "invoicing.batch.size";

    /// <summary>422: los pedidos de una tanda son obligatorios y no se repiten.</summary>
    public const string InvoiceBatchOrders = "invoicing.batch.orders";

    /// <summary>404: la tanda no existe en el tenant.</summary>
    public const string InvoiceBatchNotFound = "invoicing.batch.not_found";

    /// <summary>El pedido de una tanda no se facturó porque quien la pidió ya no tiene permiso o membresía al procesarlo.</summary>
    public const string InvoiceBatchForbidden = "invoicing.batch.forbidden";

    /// <summary>409: un pedido ya está en una tanda sin terminar; <c>details.orderIds</c> dice cuáles.</summary>
    public const string InvoiceBatchOrderInProgress = "invoicing.batch.order_in_progress";

    /// <summary>
    /// Si un código guardado y uno actual dicen lo mismo, sin mirar quién los escribió. Las filas anteriores a la mudanza de las
    /// facturas conservan el prefijo con que se guardaron (son datos de un documento legal y no se reescriben); las nuevas llevan
    /// <c>invoicing.</c>. Lo que sigue al primer punto (<c>invoice.freight_pending</c>) es la razón, igual en las dos.
    /// </summary>
    public static bool SameReason(string? stored, string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return ReasonOf(stored) is { } reason && string.Equals(reason, ReasonOf(code), StringComparison.Ordinal);
    }

    private static string? ReasonOf(string? code)
    {
        var dot = code?.IndexOf('.') ?? -1;
        return dot < 0 ? null : code![(dot + 1)..];
    }
}
