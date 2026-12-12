using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;

namespace Modules.Companies.Api;

/// <summary>
/// La versión de <c>If-Match</c> del <c>PUT /companies/{id}</c>; sin ella, 428 <c>precondition.if_match_required</c>. Copia literal de
/// <c>Modules.Catalog.Api/CatalogIfMatch.cs</c>, de <c>Modules.Purchases.Api</c>, <c>Modules.Wholesale.Api</c> y de las privadas de
/// Customers, Shopify e Integrations: Companies.Api no referencia esos módulos (ruling B5). Si cambias cómo se lee el header, cambia todas.
/// </summary>
internal static class CompaniesIfMatch
{
    public static long RequireVersion(HttpContext httpContext) =>
        TryParseVersion(httpContext.Request.Headers.IfMatch, out var version)
            ? version
            : throw new PreconditionRequiredException(
                "precondition.if_match_required",
                "A valid If-Match header containing the loaded company version is required.");

    // Acepta lo que la SPA ya manda en el resto del repo: "7" y también el débil W/"7".
    private static bool TryParseVersion(string? etag, out long version)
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
        return long.TryParse(normalized, out version) && version > 0;
    }
}
