using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;

namespace Modules.Invoicing.Api;

/// <summary>
/// El <c>If-Match</c> de Facturación electrónica. Cada módulo guarda su copia (<c>CatalogIfMatch</c>, <c>CompaniesIfMatch</c>): los módulos
/// no se referencian entre sí. Mismo contrato que el resto del repo: sin <c>If-Match</c> 428; con una versión vieja 412 (lo dice el
/// handler). A diferencia de otras entidades, la asignación de una empresa sin fila vale versión 0, así que el 0 es una versión válida.
/// </summary>
internal static class InvoicingIfMatch
{
    public static long Require(HttpContext httpContext) =>
        TryParseVersion(httpContext.Request.Headers.IfMatch, out var version)
            ? version
            : throw new PreconditionRequiredException(
                "precondition.if_match_required",
                "A valid If-Match header containing the loaded assignment version is required.");

    // Acepta lo que la SPA ya manda en el resto del repo: "7" y también el débil W/"7".
    internal static bool TryParseVersion(string? etag, out long version)
    {
        version = 0;
        if (string.IsNullOrWhiteSpace(etag))
        {
            return false;
        }

        var normalized = etag.Trim();
        if (normalized.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..].Trim();
        }

        normalized = normalized.Trim('"');
        return long.TryParse(normalized, out version) && version >= 0;
    }
}
