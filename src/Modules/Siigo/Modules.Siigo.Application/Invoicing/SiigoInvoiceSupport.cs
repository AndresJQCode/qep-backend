using BuildingBlocks.Application;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.Invoicing;

/// <summary>El pedido y la configuración de la conexión que lo factura, ya validados (moneda, empresa y conexión configurada).</summary>
internal sealed record SiigoInvoicingContext(SiigoInvoiceInput Input, SiigoSettings Settings);

/// <summary>Lo que comparten los casos de uso de facturación (spec 2026-11-18 §5.4 y §6.1): la doble capa de autorización, la carga y
/// validación del pedido (para la disponibilidad), las credenciales y el resumen de errores de Siigo. Las filas de las facturas son de
/// Facturación electrónica.</summary>
internal static class SiigoInvoiceSupport
{
    private const string SupportedCurrency = "COP";

    /// <summary>Tenant de la ruta, permiso <c>siigo.invoice.issue</c> y módulo <c>siigo</c> (403, nunca 404).</summary>
    public static Task AuthorizeAsync(
        IExecutionContext executionContext, ITenantModules tenantModules, Guid tenantId, CancellationToken cancellationToken) =>
        SiigoAuthorization.EnsureAsync(executionContext, tenantModules, tenantId, SiigoPermissions.InvoiceIssue, cancellationToken);

    /// <summary>
    /// El pedido (con las mismas precondiciones de la marca manual: anulado, ya facturado, sin pagar, datos del cliente) y la configuración
    /// de la conexión que lo factura. Moneda distinta de COP: <c>siigo.invoice.currency_unsupported</c>; cuenta de cobro sin empresa:
    /// <c>no_company</c>; empresa sin conexión configurada: <c>no_connection</c> (spec §6.1). Todos 422 y todos antes de cualquier llamada.
    /// </summary>
    public static async Task<SiigoInvoicingContext> LoadAsync(
        ISiigoOrderSource orders,
        ISiigoSettingsRepository settingsRepository,
        ISiigoCompanyAssignments assignments,
        Guid tenantId,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var input = await orders.GetAsync(tenantId, orderId, cancellationToken)
            ?? throw new ResourceNotFoundException("order.order.not_found", $"Order '{orderId}' was not found.");
        if (!string.Equals(input.Currency, SupportedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new SiigoDomainException(SiigoErrorCodes.InvoiceCurrencyUnsupported, "Only orders in Colombian pesos can be invoiced in Siigo.");
        }

        if (input.CompanyId is not { } companyId)
        {
            throw new SiigoDomainException(SiigoErrorCodes.InvoiceNoCompany, "The billing account of the order has no company.");
        }

        // Spec 2026-12-15: con qué conexión factura la empresa lo dice Facturación electrónica (la asignación vigente), no
        // siigo.settings.company_id, que sólo la espeja. Sin asignación de Siigo, o con una conexión que nunca se configuró, es lo mismo
        // de siempre: ninguna conexión factura con la empresa del pedido.
        var settings = await FindSettingsAsync(
            assignments, settingsRepository, tenantId, companyId, [.. input.Lines.Select(line => line.VariantId).Distinct()], cancellationToken)
            ?? throw new SiigoDomainException(
                SiigoErrorCodes.InvoiceNoConnection, "No Siigo connection is configured to invoice with the company of the order.");
        return new SiigoInvoicingContext(input, settings);
    }

    private static async Task<SiigoSettings?> FindSettingsAsync(
        ISiigoCompanyAssignments assignments,
        ISiigoSettingsRepository settingsRepository,
        Guid tenantId,
        Guid companyId,
        IReadOnlyCollection<Guid> variantIds,
        CancellationToken cancellationToken) =>
        await assignments.FindConnectionOfCompanyAsync(tenantId, companyId, cancellationToken) is { } connectionId
            ? await settingsRepository.FindByConnectionForInvoiceAsync(tenantId, connectionId, variantIds, cancellationToken)
            : null;

    /// <summary>Las credenciales de la conexión, o 409 <c>siigo.connection_unavailable</c> (pausada, clave rechazada, ilegible…).</summary>
    public static async Task<SiigoCredentials> CredentialsAsync(
        ISiigoConnectionDirectory connections, Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        var resolution = await connections.ResolveAsync(tenantId, connectionId, cancellationToken);
        return resolution.Credentials
            ?? throw new ResourceConflictException(
                SiigoErrorCodes.ConnectionUnavailable,
                $"The Siigo connection cannot be used right now ({resolution.UnavailableReason}).");
    }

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
