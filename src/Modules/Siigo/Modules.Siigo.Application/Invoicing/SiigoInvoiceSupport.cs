using BuildingBlocks.Application;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary>El pedido y la conexión con que factura la empresa de su cuenta de cobro.</summary>
internal sealed record SiigoInvoiceTarget(SiigoInvoiceInput Input, Guid ConnectionId);

/// <summary>Lo que comparten los casos de uso de facturación (spec 2026-11-18 §5.4 y §6.1): la doble capa de autorización, el pedido y la
/// conexión que lo factura (para la vista previa y la disponibilidad), las credenciales y el resumen de errores de Siigo. Las filas de las
/// facturas son de Facturación electrónica.</summary>
internal static class SiigoInvoiceSupport
{
    /// <summary>Tenant de la ruta, permiso <c>siigo.invoice.issue</c> y módulo <c>siigo</c> (403, nunca 404).</summary>
    public static Task AuthorizeAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, CancellationToken cancellationToken) =>
        SiigoAuthorization.EnsureAsync(executionContext, tenantModules, tenantId, SiigoPermissions.InvoiceIssue, cancellationToken);

    /// <summary>
    /// El pedido (con las mismas precondiciones de la marca manual: anulado, ya facturado, sin pagar, datos del cliente) y la conexión que
    /// lo factura, en el orden de la emisión: cuenta de cobro sin empresa, <c>siigo.invoice.no_company</c>; empresa sin conexión,
    /// <c>siigo.invoice.no_connection</c> (422, antes de cualquier llamada). Lo que depende del Proveedor de facturación (moneda y configuración) se mira
    /// después, en <see cref="SiigoInvoicingOperations"/>.
    /// </summary>
    public static async Task<SiigoInvoiceTarget> ResolveTargetAsync(
        ISiigoOrderSource orders,
        ISiigoCompanyAssignments assignments,
        Guid tenantId,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var input = await orders.GetAsync(tenantId, orderId, cancellationToken)
            ?? throw new ResourceNotFoundException("order.order.not_found", $"Order '{orderId}' was not found.");
        if (input.CompanyId is not { } companyId)
        {
            throw new SiigoDomainException(SiigoErrorCodes.InvoiceNoCompany, "The billing account of the order has no company.");
        }

        // Spec 2026-12-15: con qué conexión factura la empresa lo dice Facturación electrónica (la asignación vigente), no
        // siigo.settings.company_id, que sólo la espeja.
        var connectionId = await assignments.FindConnectionOfCompanyAsync(tenantId, companyId, cancellationToken)
            ?? throw Refuse(SiigoPreparationRefusal.NotConfigured);
        return new SiigoInvoiceTarget(input, connectionId);
    }

    /// <summary>El 422 de un rechazo de Siigo, con el mismo código que da la emisión.</summary>
    public static SiigoDomainException Refuse(SiigoPreparationRefusal reason) => reason switch
    {
        SiigoPreparationRefusal.CurrencyUnsupported => new SiigoDomainException(
            SiigoErrorCodes.InvoiceCurrencyUnsupported, "Only orders in Colombian pesos can be invoiced in Siigo."),
        SiigoPreparationRefusal.NotConfigured => new SiigoDomainException(
            SiigoErrorCodes.InvoiceNoConnection, "No Siigo connection is configured to invoice with the company of the order."),
        _ => throw new InvalidOperationException("Unknown refusal."),
    };

    /// <summary>Las credenciales para <b>emitir</b> (preparar, mandar, reenviar): sólo una conexión <c>Active</c>, o 409
    /// <c>siigo.connection_unavailable</c> (pausada, clave rechazada, ilegible…).</summary>
    public static async Task<SiigoCredentials> CredentialsAsync(
        ISiigoConnectionDirectory connections, Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        CredentialsOrConflict(await connections.ResolveAsync(tenantId, connectionId, cancellationToken));

    /// <summary>Las credenciales para hablar de una factura <b>ya emitida</b> (PDF, envío a la DIAN, consulta): también una conexión
    /// <c>Paused</c>. Pausar es dejar de emitir, no perder lo emitido. <c>NeedsAttention</c> (clave rechazada), proveedor oculto o
    /// deshabilitado y secreto ilegible siguen siendo 409 <c>siigo.connection_unavailable</c>.</summary>
    public static async Task<SiigoCredentials> CredentialsForIssuedAsync(
        ISiigoConnectionDirectory connections, Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        CredentialsOrConflict(await connections.ResolveForSetupAsync(tenantId, connectionId, cancellationToken));

    private static SiigoCredentials CredentialsOrConflict(SiigoConnectionResolution resolution) =>
        resolution.Credentials
            ?? throw new ResourceConflictException(
                SiigoErrorCodes.ConnectionUnavailable,
                $"The Siigo connection cannot be used right now ({resolution.UnavailableReason}).");

    public static SiigoInvoiceKind ParseKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? SiigoInvoiceKind.Order : Enum.Parse<SiigoInvoiceKind>(kind, ignoreCase: true);

    public static bool IsKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) || Enum.TryParse<SiigoInvoiceKind>(kind, ignoreCase: true, out _);

    /// <summary>Si la petición de la factura pudo haber salido hacia Siigo (D-2, spec 2026-11-24). Sin <c>Partner-Id</c> no se llama, y
    /// sin token la autenticación no llegó a dar con qué mandarla: en los demás motivos no se sabe, incluido un timeout o una falla de red
    /// de <c>/auth</c>, que llegan igual que los de la factura y se tratan como sin respuesta.</summary>
    public static bool LeftQep(string transientReason) =>
        transientReason is not ("partner_id_missing" or "auth_without_token");

    /// <summary>
    /// El detalle de Siigo para la fila y la pantalla: los códigos de error, sin su mensaje. Siigo repite en el mensaje los valores que
    /// rechaza (documento, dirección, nombre del cliente) y la fila se guarda y se devuelve: el spec (§5.6) pide «sin datos del cliente»
    /// y <c>SiigoNoLeakTests</c> lo amarra. La única excepción es <c>invalid_total_payments</c>, cuyo mensaje es el total esperado
    /// (un valor del negocio, no del cliente) que la pantalla muestra junto al de QEP.
    /// </summary>
    public static string ErrorDetailOf(IReadOnlyList<SiigoError> errors) =>
        string.Join(
            "; ",
            errors.Select(error =>
                string.IsNullOrWhiteSpace(error.Message) || !string.Equals(error.Code, SiigoApiErrors.InvalidTotalPayments, StringComparison.OrdinalIgnoreCase)
                    ? error.Code
                    : $"{error.Code}: {error.Message}"));
}
