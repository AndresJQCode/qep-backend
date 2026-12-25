using BuildingBlocks.Application;
using Modules.Siigo.Domain;

namespace Modules.Siigo.Application.Invoicing;

/// <summary>Lo que comparten las operaciones de facturación (spec 2026-11-18 §5.4 y §6.1): las credenciales y el resumen de errores de
/// Siigo. Las facturas, sus rutas y su autorización son de Facturación electrónica.</summary>
internal static class SiigoInvoiceSupport
{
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
